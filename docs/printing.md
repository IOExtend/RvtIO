# Printing a plan

`rvtio print` renders the plan of one level of a Revit project to a PDF page or an SVG drawing without Revit. This is the first view
renderer of the sheet printing work described in [issue #18](https://github.com/IOExtend/RvtIO/issues/18): it draws the
model geometry the reader decodes, not the linework Revit generates for a view. It is a working drawing of the level,
not yet a printed sheet.

## Use

```sh
# the levels that can be printed, with their elevation
rvtio print project.rvt --list-levels

# the plan of one level at 1:100 on the smallest paper that holds it
rvtio print project.rvt plan.pdf --level 355 --scale 100

# the same level plan exported as SVG (1 user unit = 1 mm, UTF-8 XML with scale and sheet metadata)
rvtio print project.rvt plan.svg --level 355 --scale 100

# a fixed paper size
rvtio print project.rvt plan.pdf --level "Уровень 1" --scale 200 --paper A3
```

`--level` takes the document-local element id, the original 64-bit Revit element id (or `source:<id>` / `native:<id>`),
or the exact level name (case-insensitive). `--view` and `--sheet` accept the same local and 64-bit native ID
selectors as well as view names / sheet numbers. When an element in a Revit 2024+ file was renumbered from a wide
64-bit native ID into a distinct 32-bit document-local ID, `--list-levels`, `--list-views`, and `--list-sheets` keep the
local ID in the first column for compatibility and append `source=<id>` with the lossless decimal 64-bit Revit ID
(the same value exposed by `PlanLevel.SourceElementId`, `PlanView.SourceElementId`, `ElevationView.SourceElementId`,
`PrintableSheet.SourceElementId`, and `ComposedSheet.SourceElementId`). In `--list-views` a plan whose level was
renumbered also appends `level-source=<id>` (`PlanView.SourceLevelId`); the `level <local id>` column is unchanged.
Without `--level`, the level with the most walls and columns is printed. `--scale` is the view scale denominator: 100 prints 1:100, one model metre to ten millimetres of
paper. `--paper` takes A4, A3, A2, A1 or A0; without it the smallest landscape paper that holds the drawing at the scale
is chosen, and a drawing larger than A0 is scaled down to fit. Exit codes: 0 written, 1 usage error or an unwritable
output path (also a level or view that is not printable), 2 the file cannot be read, 3 a reader limit cut a stream, 4
nothing to draw.

A view can be printed instead of a level, at the view's own view scale; plans, compass elevations, sections, 3D views
and renderings are all accepted
(one page per view, in the order given). `--all-views` prints every printable view and `--all-sheets` every numbered
sheet:

```sh
rvtio print project.rvt views.pdf --view "Уровень 1"
rvtio print project.rvt views.pdf --view "Уровень 1,Уровень 2"   # one page each
rvtio print project.rvt --list-views
rvtio print project.rvt all.pdf --all-views     # every plan and compass elevation
rvtio print project.rvt sheets.pdf --all-sheets  # every numbered sheet
```

`--list-views` prints the id, name, scale and level of every printable plan view and the id, name, scale and direction
of every compass elevation. A detail view of a plan (a DBViewPlan drawn at 1:2 to 1:24) is left out: it is not the plan
of its level. A plan view is a `DBViewPlan` of the
file whose name matches a printable level, or has "level" in it and whose view range cuts one; a section or an elevation
is left out until its renderer exists.

The library API is `RvtIO.Print.PlanPrinter`: `Levels(document)` returns the printable levels,
`Render(document, levelId, scale, options)` returns a `PdfDocument` with one page, and
`RenderSvg(document, levelId, scale, options)` returns the level plan as SVG text.
`WriteSvg(document, output, levelId, scale, options)` writes the same SVG as UTF-8 and leaves the destination stream open.
PDF and SVG share geometry, scale, and paper layout. Use finite, non-negative margins that leave a positive area on the paper.

Axis-aligned floor plans on sheets print the supported circular elevation marker with up to four attached views.
The marker's position and body and pointer families come from the RVT. Each pointer follows its view direction,
and the labels read the detail and sheet numbers from the placed viewport. The saved crop, cut height,
coarsest scale and hidden elements determine which markers and pointers appear. A marker without any view prints
as a circle with a dash. The circle names the sheet when the shown views share it and stays empty when they are on
different sheets. On a turned marker the sheet and detail numbers stay level while their places turn with the marker, and a view name runs along the side of its pointer, never upside down.
On sheets, walls in a plan with a saved unshaded hidden-line style use a white base under their outlines.
At the saved cut height, closed wall sections use the model faces and their opening loops. The cut retains
mitred ends, jambs and shared-wall joins. Saved hosted opening spans remain clear even where the model section
has a solid face above or below the opening. Such cases use the wall-axis outline with its saved gaps.
A wall below the cut and within the saved plan range uses its horizontal top face when that face covers the
wall's plan projection. The outline uses the Walls projection pen.
Opaque plans also retain the visible outlines of supported closed fixture components below the cut, even
when the same saved face belongs to more than one component. A rigid instance placement carries the
saved circular arcs into the view. Matching runs on horizontal face boundaries use the arc samples for
projection and occlusion. Furniture profiles honor saved top-plan face visibility and clip component
outlines where higher visible faces cover them.
Visible outline spans use the projection pen of their source geometry style when the saved pen table
resolves its width.
The fallback outline of a revolved generic model below the cut uses the exterior of its placed face polygons.
An occurrence trimmed by its saved bounds retains that trim in the plan outline.
Transparent coaxial fixtures below the cut can use the circular tangencies of their saved revolved faces.
The projected arcs must complete each circle, and the saved occurrence bounds limit the ink.
Opaque plans clip supported closed generic-model instances between the saved bottom and cut planes.
The visible projection has a white mask, and the closed section uses the category's cut pen. Shared
projection spans use the cut pen once. Open geometry and nested cut rings are outside this path.
The projected outline keeps distinct edges of thin facets before testing them for coverage.
Plans also print closed horizontal detail circles with the default line style from the owning
view, using their stored centre and radius, view visibility and the Lines projection pen.
Plans cut supported closed curtain panels and mullions at the saved cut height and use their category cut pens.
Horizontal mullions below the cut and within the saved plan range project their highest faces with the projection pen.
Curtain outlines respect the viewport crop, category visibility, and hidden components and hosts.
Some narrow curtain cells contain mullions and a saved panel record without drawable geometry. When the
closed cuts of the panels and mullions cover the host from end to end, the plan prints those profiles
without adding the fallback wall outline. The cuts of every curtain host and the doors the wall hosts count,
and the span of one wall thickness at each end, where the wall joins the next, may stay uncovered. A corner
post thicker than the wall belongs to it when the centre of its cut lies within the wall. A pane whose faces
meet edge to edge within a micron of a foot is closed although the saved flag is not.
Plans use closed column sections at the saved cut height, with the column category's cut pen and the
material's supported drafting hatch. A matching vertical cylinder in the placed symbol supplies a
circular outline. The bounding footprint provides the fallback when the cut is unavailable.
A straight section trace in an axis-aligned plan can print the supported filled head and tail. The view
type supplies the symbols, their bounds fix the size on paper, and the placed viewport supplies
the detail and sheet numbers.

A title block label prints the sheet number and name, drawn, checked, designed and approved by, the sheet issue
date, the print date, the view scale and the project information fields, and any project or shared text parameter
that the sheet or the project information stores. A label with several parameters prints them in their saved order,
each with its prefix, suffix and the spaces saved before it. A parameter without a value is left out with its prefix
and suffix. The line break saved with a parameter starts a new line only when both that parameter and the one before
it print; this rule was not compared with Revit. Numbers, lengths and yes/no values, which need Revit's formatting,
and the current revision fields of the sheet, which depend on the revision clouds on it, are left out.

Horizontal title block labels with a saved regular Arial style use Windows Arial layout metrics
at their saved size for alignment, wrapping and baselines. Centered labels use a half-pixel inset
toward the left at the 384 dpi layout resolution. A horizontal fixed text of the title block family
whose RTF font table names only Arial and sets no bold or italic run is laid out the same way. So are the labels of
the saved symbols that share the title block's label drawing (room, door, window, lighting and planting tags, grid and
level heads, callout heads and section marks) when their style is regular Arial. The PDF still embeds
the vector font.

## Images

The title block family's logo is read from the file: Revit keeps the placed image files in the partition streams, so the
reader decodes the PNG to an RGB raster and the PDF writer embeds it with Flate compression. The renderer follows the
title block symbol's GImage to its ImageSymbol and image holder, and uses the stored origin, dimensions and scale
for axis-aligned placements. The constructed title block strip keeps its existing logo fallback.

The images are read from the file at `RvtDocument.SourcePath`. A document opened from a stream (`RvtDocument.OpenStream`) has
no path, so the logo is left out of the title block strip, a rendering view placed on a sheet draws no image, and a rendering
view printed on its own is drawn as the isometric massing of the model, as a 3D view is.

## Drafting views

On a sheet, a drafting viewport prints its owned straight detail lines and circular arcs using the stored
view origin, scale and crop. Line styles supply the model pen weight, color and pattern. The sheet also prints
the supported text notes and circular family annotations at their saved locations. Horizontal notes with
bottom-left, middle-left or middle-right anchors retain their saved frames, wrapping, opaque backgrounds,
uniform underlining and decoded leaders. A leader of a text note, here or in a model view, ends with the filled
or open arrow that its text type names. Regular Arial notes use the 384 dpi layout metrics
for their baselines, line widths and wrapping. An embedded CAD import
prints the supported lines, circular arcs, polylines and labels from its saved symbol, with the
import instance's transform and layer styles. Plain multiline labels keep their saved lines and pitch.
Labels use their saved alignment; Arial Narrow and Arial Black keep their widths (see [Fonts](#fonts)).
Filled polylines and planar fills use their saved colors. Continuous CAD hatches follow the
saved grid spacing and origin and are clipped to the face boundaries, including holes.
Nested CAD blocks keep their saved transforms when placed in the viewport.

A drafting or legend viewport also prints its filled regions and the fills and lines of its detail components.
They and the detail lines are drawn from back to front in the order the view stores, so a masking region of a
component hides the lines drawn before it. Without a stored order the filled items go under the lines.
Elements and categories that the drafting or legend view hides are left out.

A drafting viewport prints a generic annotation symbol that has no fixed text with the lines and arcs its type
shows, including those of nested symbols, in the annotation pens, then its leaders with their filled or open
arrowheads. The labels and filled regions of these symbols are not drawn.

## Legends and sheet notes

Placed legend views print their detail curves and supported text notes using the viewport offset, model scale
and saved view axes. The horizontal notes preserve the top-left, bottom-left or bottom-center anchor,
their opaque backgrounds and uniform RTF underlining. Sheet-owned detail curves use paper coordinates, the model pen
row of the finest scale (the row nearest to 1:1) and round caps. Supported centered sheet notes use their saved alignment and bold style, and their
opaque background follows the text laid out on the page.

The other horizontal notes of plans, drafting views, legends and sheets, unless italic, are placed from their saved
anchor: the left, center or right side and the top, middle or bottom of the note box. Their lines are left aligned
or aligned like that side, and they keep wrapping, bold and underline, frames, backgrounds and leaders.

Legend family instances with a saved paper-scale placement use their stored outlines and label previews.
A solid filled region prints when its closed sketch and the matching inked edges are available. The
structural sample's legend prints its rebar tag, grid head, spot elevation and view title this way.
Span-direction legends print the symbol's four spans at their saved lengths and keep the authored
arrowheads at the tips. The selected type's family parameter associations control which strokes and
solid regions are visible. The reference lines used as family constraints stay in the family editor.

A legend component keeps the graphics of its saved view of a family type. A flat symbol prints with its lines, arcs
and filled faces, in the line styles it was saved with, at the model pen widths of the view's scale; ellipses, splines
and text in it are not drawn. A component that keeps a face without a fill shows a three-dimensional body; it is left
out, since the body would have to be projected.

An unplaced detail group can retain a numbered sheet in the RVT. When its saved group extent is available,
the composer centers the geometry on custom paper from the group bounds. It uses model pens for the
detail curves and omits the synthetic paper frame and title block. The paper dimensions are rounded to
the 300 dpi grid used by Revit PDF export.

In a cropped section with annotation crop disabled, supported model levels use the intersection of the
section plane and the saved level envelope. The model crop limits the vertical range. The expanded model crop
limits the line horizontally, and the level type supplies the right-end bubble flag, line pen and dash pattern.
Section grids of any discipline that store no per-view datum extent use the same crop margin and retain their own
top and bottom limits, so the bubbles stand above the cropped section as they do in the reference.
A cropped plan without per-view datum extents, or with annotation crop off, takes the same fixed paper margin for its
grids; only a view that crops annotations reads the end segment length of the grid type, and it falls back to the model
grid drawing when that length is not a plausible paper length.
A plan grid whose type sets Center Segment to None prints only its two end segments. Each one runs from its own end of
the grid for the length that the view keeps for that grid, in model units, or for the end segment length of the type,
on paper, when the view keeps none. A grid that the crop trims, a grid with a missing or zero length, and a grid whose
end segments meet still print as one line, because no sample shows where Revit measures the end segments in those
cases. Grids whose type sets Center Segment to Custom also print continuous with the center segment's pattern.

Hidden Line mechanical and electrical sections print the supported architectural and structural
outlines in the default Revit PDF halftone. Walls, floors, structural columns and curtain system
panels and mullions keep their category pens and use the original stroke color blended with white.

The same halftone applies to wall outlines, curtain profiles, stairs, railings and generic model
strokes in Hidden Line mechanical and electrical plans. A saved door symbol, and the lines a window family draws
for its plan, take the faded colour of each of their line styles there. The leaf and swing of a door that has no saved
symbol take the faded colour of the Doors category and its projection pen there (0.1 mm at 1:100 on the
electrical sample: E201 1.09 to 1.07, E301 1.19 to 1.18). Lighting fixture and wiring glyphs retain
their saved strokes. Medium-detail plans print the saved front cut pattern of a wall type with a single
material layer when the wall section closes and cut patterns are visible. The model origin anchors the
drafting grid. The wall profile and viewport crop bound the continuous and dashed strokes, which use the
material color in engineering halftone. In those views, a structural column cut uses the material's
drafting pattern and the cut pen of the saved geometry subcategory when the crossing faces agree on
one style. For a verified round column, the hatch ends at the analytic circle. The plan also cuts closed
vertical cylinders stored directly on a structural column instance when its caps and cylindrical
patches define the same radius and axis.

In Hidden Line plans, a visible wall from another level contributes its closed body section when
its height spans the saved cut plane. The section keeps the breaks for openings at that height.
Curtain panels and mullions supply their own profiles. When a curtain wall's saved grid resolves all
panels and its visible cells have plan geometry, the printer uses the component profiles for the
plan cut. A wall whose saved grid order the reader cannot decode takes the panels the file hosts on it as
its panels; the hosted panels equal the saved order on every wall where both exist. A wall with unresolved
cells retains the fallback outline.
The saved top plane excludes a hosted opening whose cut loop lies entirely above the view.
This keeps the windows of upper storeys from cutting a continuous wall in a lower plan.
Vertical family cut loops supply the gaps and jambs of their host walls. An opening receives its
own plan outline only when its projected loop encloses an area, as it does for a skylight.
In architectural Hidden Line plans, a window cut through the view plane can show the projection
joint between the host's exposed sill face and a visible floor at the same elevation. The joint
uses the wall projection pen and ends at the saved window opening or at an overlying floor.
Hosted windows with closed, styled planar solids print the frame, sash and glazing profiles at the
saved cut height. The projection below the cut uses the visible outlines of those solids within
the plan range. Each component uses its saved cut and projection pen.

Medium and Fine architectural Hidden Line plans draw the boundaries of saved compound wall layers.
For a closed cut of a straight wall, the saved flip determines which side is exterior and the
saved layer widths must match the thickness of the cut. Material drafting grids and colors fill the
corresponding bands at paper scale. The cut profile and viewport crop keep both the boundaries and the
pattern inside the wall, including at openings. Hiding the wall cut pattern category hides the
pattern strokes while keeping the boundaries. Layer wrapping at openings and joins is still unresolved.

An opaque plan shows the full projection of a generic model above the cut plane when its
lowest point is at or below the saved top plane. The projected edges use the category's projection pen.

A legacy sketched stair on its saved top level prints the straight riser curves and boundary lines
from its owned stair symbol. The upper Hidden Line plan uses the stored level association even
when the run extends below the plan's view depth. The view's visibility and wall cuts apply to
the resulting projection.
The owning stair determines completeness. Its uniquely linked symbol can retain the incomplete
flag and still supply validated riser and boundary curves.
The upper plan also prints the stair's saved down label when the stair has it enabled: centred over
the last riser, moved by its saved offset, in the text of the stair type. A view that hides the up or
down text subcategory leaves out that label. The down arrow of these stairs is not drawn.

On the saved base level, a straight initial flight uses the first riser's saved elevation, the
riser height and the view cut elevation to place the diagonal break. The lower plan draws the
part below the break solid and applies the saved above-cut outline style to the remaining
risers and boundaries. The saved projection pens supply their weights and colors.
The type enables the zigzag in the break mark, with the same paper dimensions at each scale.
The printer divides each crossing riser at every intersection with that printed outline.
Paired closed side stringers with zero offset set the full span of the diagonal. Where the
saved sides continue as two parallel chains, the printer draws the inner and outer edges from
the saved thickness, using the support style below and above the cut. The view's category
visibility applies to each group. The lower plan can also read a hosted railing's paired
straight-edged outline chains from its own saved symbol. It places them at the first
flight's elevation and uses the saved endpoint heights to select which edges cross the
break. The full cut diagonal carries across the railing when the stair has closed side
stringers. Below the break, the top rail supplies the solid outline and its cross edge.
Above it, the saved rails supply distinct dashed outlines with their original segment
endpoints. In architectural Hidden Line plans the opaque part of the first flight clips lower
floor surface patterns along the saved risers, the supported side stringers and the zigzag.
The floor pattern remains visible under the dashed part above the break.
The remaining differences include stringer turns.
The legacy stair's own flags control the arrow and text independently. An enabled rise label
with its original placement prints at paper size over the first riser. A straight sketch run
supplies the up arrow's axis and tread spacing. On the first flight the tip ends on the last
whole tread position at least half a tread short of the diagonal. A matching returning flight
above the break prints the full authored axis.

An uncropped, axis-aligned plan prints its saved horizontal notes and leaders through the same
viewport transform as the plan geometry.

Cropped Hidden Line engineering sections support the horizontal boundaries of single-space HVAC
zones whose rectangular section covers the full crop width. The section intersects the saved space
body. A bounding floor supplies its mid-plane, and a free boundary follows the authored space limit.
Zone visibility and phase apply before drawing with the saved Boundary subcategory pen.

A Hidden Line engineering section at Coarse detail draws each duct, duct fitting, flex duct and pipe as the single
line saved for the plan, inked with the projection pen of its category (the Object Styles pen at the section scale),
as the reference does. A run or a pipe seen from the side whose axis is in front of the cutting plane has no line,
also when the plane passes through its body. Fine and Medium sections keep the outlines of the body.
A Fine Hidden Line mechanical or electrical section draws a pipe, a pipe fitting or a flexible duct
whole by the saved patches of its round surfaces, which the file keeps without a mesh of their own:
the joints between facets that face the view are not drawn, the silhouettes are, and those lines are
hidden by their depth along them where they pass behind other faces.

## Clipped shaded views and itemized equipment schedules

A shaded orthographic viewport with an active section box uses the saved camera, viewport scale and box.
The view's stored excluded categories apply before the geometry is drawn. The shaded renderer uses material
colors, supported face edges and visible solid category projection fills. In saved 3D views without a
viewport crop, supported plain text notes and leaders use their stored positions, paper sizes and text axes.
View-relative lighting and other 3D note styles still require support.

On cropped mechanical sheet plans at Coarse detail, straight duct and pipe traces use their saved axes.
Supported fittings use the linework saved on the placed symbol for that detail level. The view's range
and crop bound these traces. Equipment and air terminals use their projected body outlines when their
bodies fit inside the view range. The viewport uses the saved grid head when no per-view datum override
is present. Rectangular perpendicular duct taps use reciprocal fitting and duct connectors, with the
symbol starting at the host duct's saved connector position. An upright duct, whose saved axis has no
length in plan, prints its rise or drop symbol instead: the outline of its top face with the slash,
backslash or cross that its system type names. The symbol takes the Rise / Drop subcategory of ducts
where the cut plane passes through the duct and the Drop subcategory where the whole duct lies under
or over it, with that subcategory's pen and line pattern, and none where the view hides that
subcategory. In a plan saved with the Shading style, edges and ambient light alone, the top face is an
opaque face: it is filled with the grey of a face with no material (197 of 255) when neither the face nor
the Ducts category assigns one, and the parts of lower duct and pipe traces that pass under it are
hidden. A top that has a material hides them too but is left unfilled: the colour of a material is not
drawn there yet. A view that shows hidden lines draws those parts in the line style of Mechanical
Settings, without the inside and outside gaps, as Revit prints them there; mechanical equipment in such
a plan takes the same grey. Other plan styles, the fill of filled symbols and the symbol of a duct turned
in plan are not drawn yet. Shaded plans draw supported continuous
floor patterns at their saved position and spacing, clip them to the face and its openings, and apply
the saved halftone brightness.

Architectural Hidden Line plans with surface patterns enabled print continuous and dashed
model grids from the saved placement on visible horizontal floor faces in the view range.
The face boundary and its openings clip the strokes, and the saved surface colour applies.
The view's linework override table is read in queue order so the view flags and range that
follow it remain aligned.

Horizontal quarter-turn pipe elbows use their saved arc and marks. When single-line fitting annotation
scaling is enabled, reciprocal connections let the printer place the arc and adjacent pipe ends at
the saved paper size. Fine mechanical sections use the crop margin for model-extent grids that
cross the section when annotation cropping is off.

Itemized schedules can read the instance Mark, type Manufacturer and Model, and Family and Type. A saved
Begins With condition uses a case-sensitive match. Rows use the final element and type data, and the full
row count must agree with the saved table. A stored initial spacer separates the header and body grids.

## Electrical plans and matchlines

Sheet plans print two- and three-vertex arc wires in their owning view. The middle vertex controls a
quadratic spline. The stored circular flag sets its rational weight using the projected starting
tangent and chord. Only the portions of the spline inside the saved model crop are written to the PDF.
A wire end that follows its device, which is an end whose saved dynamic-update flag is set, stops at the
device symbol. The larger planar component of the end's saved offset vector is the half extent of the symbol in
feet, read when it is at least a quarter of a foot. The wire is cut where its saved curve leaves the square of that
half size around the end, and the arc is drawn again between the two cut points around the same middle vertex
with the weight recomputed from the new chord, so it bulges more than the part of the saved curve it replaces.
An end without the flag runs to its saved point.
Where the view prints the annotation symbol of a device, the same offset vector holds, in paper feet along the x and z
axes of the device, the point on the symbol the wire starts from. The device is the one the wire's connector names, and the arc is
drawn again from that point around the same middle vertex.

Wires carry filled arrows that point toward their panel, one for each circuit. A home run, with one end at a device and
the other connected to nothing, shows them at the free end for every circuit that the wires of the view reach through
the connectors of the devices. A wire further on shows them at its home run end for the circuits behind it, when none
of those circuits is also on the home run side and every circuit has a number. The arrowhead is the type the project's
wiring settings name. The arrows are filled and outlined with the pen and colour of the home run arrows subcategory of
wires, and a view that turns it off prints none. Each arrow points along the tangent of the wire with its tip one arrow size beyond its place, and
the places step back from the end by the arrow size, taken as a share of the wire's length in the parameter of the
curve. Circuits of more than one pole, the setting of a single arrow, and arrowheads that are not filled arrows are not
drawn.

A saved wire tag without a leader whose label holds the circuits of the wire prints them at the tag's saved head. A home
run lists the circuit numbers in rising order and writes one `<unnamed>` when none of its circuits has a number yet, as
does a wire connected to nothing. Tags of other wires are not drawn, nor are numbers that are not whole numbers when a
home run carries more than one.

The electrical discipline suppresses generated room fills, tags and legends.
Decoded room schemes, authored tags and placed legends remain available. Medium-detail electrical plans
print the saved plan linework of lighting fixtures whose placed body bounds intersect the primary
view range. The placement selects the facing side of a horizontal symbol when that side is decoded.
Unbounded symbol arcs print as closed circles. Coaxial fixture bodies without plan linework use
their visible circular rims and the radial extrema of their revolved surfaces, with the lighting
fixture projection pen. The circular caps bound the parts hidden by the body. The projection
requires complete circular boundaries and a clear view of each surviving ring. When the bounds
or range are unavailable, the saved level selects fixtures. Single-host lighting fixture tags with
a horizontal, leaderless Type Mark label print at the saved tag head using the family's text size.

Medium-detail electrical plans draw horizontal pipe axes inside the saved view range. Reciprocal
connections shorten those axes around tees, adjacent transitions and horizontal quarter-turn elbows
using the saved paper annotation size. Horizontal tees and elbows print with the fitting pen.
Vertical tee branches use the pipe rise or drop subcategory, and so does the circle of a tee on a
riser, whose run points along the view and whose branch is level. A family may draw an elbow's end
mark as one line or as two halves; Coarse mechanical plans read both too. A reducer whose family z
axis is vertical prints the lines its family shows below Fine detail from above, scaled to the
annotation size along the connected pipe. Next to a tee or a quarter-turn elbow it takes the far
end of that fitting's symbol. A reducer gets no symbol when it is placed in another orientation,
when no pipe is connected to it directly, or when its family lines do not start at its origin.
Symbols of pipes stacked above each other all print: the lower ones are not hidden.

Floor plans print the annotation symbols of electrical devices, such as switches, sensors and receptacles. The
type of the device keeps one symbol for each nested annotation family: its lines, its labels, the detail levels it
shows at, and its anchor point in the family. The anchor moves and scales with the model, while the symbol keeps its
size on paper. The top of the symbol points away from the face the device is placed on. Only devices on vertical
faces whose family has Maintain Annotation Orientation set are drawn, and only the annotation seen from above.
Devices on floors and ceilings, families without that setting, and the annotations of other categories, such as air
terminals and sprinklers, are not drawn.

Straight matchlines without vertical limits use the profiles stored in their sketches. Their annotation
pen and fitted line pattern are taken from Object Styles. Supported cropped plans trim the profile to
the saved annotation crop before fitting the dashes. Wire ends attached by an offset shorter than a quarter of a
foot to something without an annotation symbol, the opaque symbol that hides a wire end running to a device centre, wire
tick marks, tags of wires between devices, type-dependent tag outlines, lighting fixture display in the view depth
below the primary range, and families without a decoded symbol still need display support.

## Graphical column schedules

An unrotated graphical column schedule on a sheet uses the saved viewport offset, level elevations, grid
intersections, paper dimensions and segment ranges. The grid and its headings follow the complete schedule.
The segment range controls which columns and type tags appear in each placement. Hidden levels still
contribute to the grid bounds. Rectangular column outlines use the decoded solid bounds, including ends
shortened by joins, and fall back to the instance bounds. Flat Colors uses the structural material colour.
The outline takes the projection pen, colour and fitted line pattern from Structural Columns Object Styles.
The schedule's category overrides and then its individual column overrides replace the corresponding
properties. A saved solid pattern also replaces an inherited dashed pattern.
An analytic round body owned by the column also prints its two vertical tangents with model pen 2 and grey ink.
The tangents use individual column overrides independently of the category outline.
The title, levels, and location labels use their saved font family and emphasis when a bundled font stands in for the
face (see [Fonts](#fonts)). Liberation Mono takes the cap height of Courier New (1170 of 2048 units against its own
1349), so the 2.4 mm titles still print at 12 pt.
A named font is sized from the cap height of the regular face of its family and rounded to half a point: the
saved 2.4 mm caps of a Courier New Bold Italic title print at 12 pt, as the reference does, where the caps of
the bold italic face alone would give 11.5 pt. The reference also sets the title 1.9 mm to the right of the
band centre, the same on every row and band width of the seven rst_advanced schedules (measured on 17 titles;
the text starts within 0.05 pt of the reference). Together this lowers the gray error of those sheets by
about 0.07 each (S-2.2 1.02 to 0.94); no other sheet of the five samples changes. The reference sets the level
labels and "Column Locations" in a box one inset (a twentieth of the level column width) off its rule: a label
under the rule hangs from it by the ascent of its font and a label above the rule stands off it by the descent,
each with half the line gap of the font. Arial Black names and elevations then land within 0.02 mm of the
reference (it sets them 3.52 mm above and 6.20 mm below the level line, where fixed fractions of the cap height
left them 0.2 mm and 0.5 mm off), and Arial "Column Locations" within 0.02 mm (5.61 mm below the footer rule).
That lowers the gray error of the seven rst_advanced schedules by 0.08 to 0.20 each (S-2.2 0.94 to 0.75). A
label in a font that is not available keeps the cap-height fractions. The reference hangs the title from the top
rule of its band by the ascent of its font in the Windows layout at 384 dpi (55 px for Courier New Bold Italic at
12 pt, which is 10.31 pt below the rule; every measured band is 13.0 pt high, so the reference does not show whether
the title is centred or hung in a band of another height); in a font that is not bundled the title keeps its caps
centred in the band. That puts the title baseline within 0.01 pt of the reference.
Supported local type tags use their saved head and family label. A centred tag label of regular Arial is laid out
along its text by its width in the Windows Arial layout, with the half-pixel inset of a title block label, so that
a vertical tag starts within 0.1 pt of the reference along its text instead of about half a point behind it.
Grouped locations, non-default width factors and detailed column profiles still require separate handling.

## Structural column tables

Placed, itemized structural column tables can print the family, type, instance length, base and top levels
and their offsets. The reader resolves the level and type references and applies the project's length format.
The evaluated row count must agree with the stored section. This covers local, unsorted and unfiltered
tables with those built-in instance fields. If the definition includes an initial spacer, it prints as a
gap between the header and the body grid.

## 3D views

On a sheet, a supported Flat Colors or Realistic 3D view uses its saved orthographic camera, viewport position
and scale. The projection uses the RVT material colours (Flat Colors the stored shading colour, Realistic the colour
of the material's appearance asset, see below), the saved switches for edges and surface patterns,
and the view's element and category visibility, including the visibility of an element's owner. It follows the
crop and the section box when enabled. With edges on, a planar face also gets an edge where the box cuts it, in
the cut pen of its category, or in the projection pen for a category that Revit never cuts. A solid of a category
that Revit never cuts, such as a duct, gets a face on the box where the box cuts through it, in its material and with
its outline. The face is left out when the cut does not close or the faces around it differ in material. Solids of
the other categories stay open there: Revit shows the cut graphics of their layers, which are not drawn. For surface
transparency, the element override takes precedence over
the category override and material. Standalone shape-driven bars in their ordinary non-solid, obscured mode
use the saved centre lines and projection pen. The centre lines are depth-tested against solids and show
through transparent surfaces. Realistic appearance textures, other graphics overrides, per-position
presentation and solid or unobscured reinforcement still need separate handling.

The view's Parts Visibility decides between parts and the elements they divide. Show Parts draws the parts and leaves
out each element they divide; a part that was divided again is left out for its own parts, so the joints between the
last parts print as edges, as in Revit. Show Original leaves the parts out, Show Both draws both, and a part that is
excluded never prints. A view that shows parts but hides the Parts category draws the original elements, as Revit does.
The elements that were divided, and the parts that were divided again, are the ones the file's part makers name
(`PartMaker.m_dividedElementIds`; an element of a linked model is not one of this file's). In rst_basic they are the
four divided `CL_W1` walls and four of their parts. The reader does not recover the geometry of parts in every release:
it does for the Revit 2022 rst_basic, not for its 2024 and 2026 copies. Where one of the file's parts has no geometry
(excluded parts and parts divided again aside), a Show Parts view prints the original elements and leaves the parts
out. Plans, elevations and sections do not follow the setting yet.

A Shaded 3D view with a saved section box and a sun that follows the camera prints with its saved light. The file
keeps the lighting of every 3D view in its graphic display (`ViewDisplayLighting`: ambient, sunlight and shadow
intensities and the id of the sun setting; `ViewDisplayShadows`: cast shadows) and the sun itself in a
`SunAndShadowSettings` element owned by the view. When that setting is relative to the view, its azimuth and
altitude are in the camera's own frame: the azimuth turns from the viewing direction towards the right of the
screen and the altitude rises from the plane of the view's horizontal axes towards its up axis. In an isometric view
the same angles therefore give a sun higher above the horizon than the number suggests (35° becomes about 53°).
The print lights each face with the model calibrated for the solar study, a floor of `0.2 + sunlight x sun.z²` plus the
cosine to the sun, with the saved sunlight intensity, and darkens the faces turned from the sun by the saved shadow
intensity; with cast shadows on, the shadow pass of the solar study runs as well. A face with a category fill keeps
the fill colour under the light. A view with ambient light other than zero, a sun fixed in the model, another
lighting scheme or a sun below the horizon keeps the flat tones. Against the native export the lit tones still run
about 2% high (top faces 194 against 190, shadowed faces 78 against 75); the cause was not traced.

A Realistic view draws the colour of each material's appearance asset instead of the stored shading colour. The file
keeps the whole asset in the material's own block, after the string `assetlibrary_base.fbx`, as named properties:
a property is its name, eight zero bytes and a value, and a colour is four doubles (red, green, blue, alpha), each a
byte over 255. The colour property depends on the schema of the asset: `generic_diffuse` (Generic), `metal_color`,
`plasticvinyl_color`, `concrete_color`, `wallpaint_color`, `ceramic_color` and `metallicpaint_base_color`. A colour
with an image linked to it (the property then carries `[0][1][FFFFFFFF][0x0157]` in place of the zero bytes), a
tint of a texture (Hardwood, Stone, Masonry) and a glass or water transmittance are not read: Revit draws the image
there, which the file does not hold, so those materials keep the stored shading colour. A Realistic view with a
saved camera-relative sun is lit like a Shaded one, with its own weights: each face is the asset colour times
`0.75 + 0.7 x max(0, cosine to the sun)`. The Realistic views the samples print carry Sunlight 30 (S202) and
Sunlight 73 (S001) and fit the same weights, so the Sunlight slider does not scale them; scaling the sun term with it
(`0.7 x Sunlight / 30`) brightened S001 past its reference (gray error 5.33 against 5.06). The weights come from a grid
fit over rst_basic S001 and S202 (gray error 6.7 to 5.1 and 4.2 to 3.8). The wood and the steel plate of S001 still
differ because their textures are not decoded: a material whose asset links an image (the Hardwood `hardwood_color`
here) keeps its stored shading colour, which is much paler than the texture Revit draws.

A round member (a pile or a round column) in a Consistent Colors view with edges on prints the outline Revit draws on
a smooth surface: the two silhouettes and the rims, but not the joints between the facets of one cylinder. The file keeps the
facets of such a member without a mesh marker; the source face of a facet (one per half of the cylinder) names its
smooth surface in the mesh node, and two facets that face the same side stay unstroked. These strokes print on top of the
image at the full pen width, over the transparent faces: stroked into the facet, a stroke lost its outer half and the
tint of a transparent face dimmed the rest. In rst_basic S203 (Central Pile, Consistent Colors with a 66% transparent
category) the piles gain their black outlines (gray error 1.29 to 1.17, S001 3.35 to 3.28). The outlines of the plane
faces (the edge of the pile cap) still stroke inside their face at half width; drawing them on top as well made S001
and S203 worse (3.51 and 1.23), so they stay as they were.

Supported analytical beams, columns and braces use the saved colour, line weight and endpoints of their
straight display segments when the view shows analytical model categories. They follow the view's element and
category visibility, including the subcategory of each segment, plus the saved crop and section box. An
analytical-only viewport prints the segments as vectors. With visible model faces they use the same depth
test as the other model strokes.

Other 3D views and 3D views printed on their own use the isometric projection from above the south west corner.
An analysis view with a decoded orthographic camera and an active model section box prints the model at its saved
sheet position and scale, using the RVT material colours.
The view's saved category visibility controls which model geometry
appears and casts shadows. The section box clips the geometry in model space. With patterns enabled,
its vertical terrain cuts use the soil material's drafting hatch and colour. The camera foreshortens
the saved paper-sized grid on each cut plane. The grid starts from the model origin projected onto
that plane.
Geometry in a family definition is collected through its placed instances. The owner chain keeps
definition members out of the shaded scene and the solar shadow pass. In the architectural sample,
the copied retaining wall in the water family had been casting a second shadow across the west
courtyard. Hiding the definition wall in Revit 2022 left the courtyard raster unchanged. Excluding
the definition in RvtIO reduces the courtyard's mean RGB error against the supplied export from
15.21 to 7.23 at 288 dpi.
RPC planting appears and casts shadows when its saved outline fits the active section box. Oblique
planes use the type outline in its saved instance placement when it reproduces the saved world outline.
Both sides of its polygon meshes draw and cast shadows. In the supported shaded lighting mode with zero configured
ambient light, opaque faces use the active sun direction, the saved sunlight setting and the visible side's normal.
The saved material smoothness and shininess control reflected highlights on sunlit faces. Unassigned faces use neutral
gray. Terrain cuts use their diffuse tint and their hatch keeps its material colour.
For a multi-day study with fixed hours, the saved study settings supply the compass size, ground level, dates,
time range and active frame. The compass follows true north from the active project location. Its ring alternates
opaque gray (RGB 138 in the Revit PDF) and half-transparent white in 15-degree sectors. The first
gray sector begins at azimuth 359 degrees. Model shadows reach opaque sectors at the compass's
saved ground-plane depth using the view's shadow intensity.
The compass draws a tick every five degrees in both sector colors. Every third tick begins at the
inner radius and extends to 110% of that radius. The true north and east axes also extend to 110%
of the inner radius. Both the axes and ticks use a 0.09 mm gray paper pen, with coverage computed
after projection onto the sheet.
The latitude, longitude and time zone drive the solar band and dates. A fixed-hour study uses the same daily
declination and equation of time for the band, the hour boundaries and the active sun. The active frame and
hour boundary use apparent positions with atmospheric refraction and stop at the geometric horizon.
The active frame displays its time and shades the exposed side of the solar band.
In the Revit 2022 sample, the sun-direction error over 4,392 frames falls from 2.97 to 0.0021 degrees RMS.
A native control also confirms cast shadows when the frame is held at the horizon.
The start and end dates mark separate daily guides when their full dates differ, including studies that
start and end on the same month and day in different years. Daily guides use a fixed daily declination
and include atmospheric refraction above the geometric horizon. The orange guide strokes are 0.25 mm on paper.
The saved clock times and the geometric horizon form the time boundaries of the study area.
Guide strokes use the depth of the projected solar curve where it crosses an opaque model surface.
On A101, terrain hides a span of the lower orange horizon guide. At 288 dpi, clipping that span
reduces RGB mean absolute error from 25.72 to 16.02 in the affected crop.
The boundary time labels keep the saved clock times and stop at the horizon. Date labels sit outside the daily
guides at sunrise. The active day's sunrise and sunset labels sit inside the horizon and use the same daily
ephemeris as the guide, rounded to the nearest minute. The active time is centered above the sun marker.
The compass letters and time and date labels scale with the printed band radius, with font sizes rounded
to half-point increments.
Opaque model geometry hides the compass ring, axes and ticks where the ground plane lies behind the model.
In the supported shaded lighting mode, a visible side of the solar band can contain several passes
over the same declination and hour angle. Each pass transmits half the background. Native controls
in the Solar Analysis view preserve about 51% of the blue channel with one pass and 26% with two.
When both sides overlap, the band compounds their transmission and averages the two tint orders.
The active sun marker is a sphere split at the model-north meridian. The saved view edge setting
controls the outline and meridian stroke. The sphere remains visible in both styles, and the visible
solar band tints the portions behind it. The far side uses the ambient tint. Where both sides are in
front of the sphere, their blended colour averages the two layer orders. Native DXF controls at two
frames give the same sphere radius, five percent of the solar band radius.
When the view enables lighting and cast shadows, opaque geometry casts shadows on model faces, terrain and the
saved ground plane at the active hour using the saved shadow intensity. The section box clips the model geometry.
Ground-plane shadows can extend beyond the section box up to the view crop. The solar annotation can be hidden independently.
Graphics transparency is composited at each pixel in depth order over the lit geometry behind the panes.
Panes use the saved material tint under solar lighting and receive cast shadows at their own depth. The front
solar band tint follows the model or ground receiver's shadow tone. A curtain wall with all its saved panels
resolved draws the panels and mullions. Solar studies use a 300 dpi raster with a maximum of 3072 pixels per axis.
The view's surface-pattern switch controls continuous and dashed model grids anchored to their saved face placement.
For narrow continuous model patterns in a lit solar study, the raster mixes the saved foreground pattern color with
the unlit material color. The projected length of a stroke determines its opacity at raster resolution. The resulting
tone can approach the lit face color on a foreshortened surface.
The edge switch adds saved planar boundary loops and the visible edges of entourage meshes with their
projection pens. Solar studies also draw the edges where the section box clips a floor face, using the
floor category's cut pen. Saved primary and secondary terrain contours and the outline of the terrain
cut by the section box use their projection pens and follow the painted faces,
so openings, foreground geometry and the model section box hide the corresponding parts.
In the A101 Solar Analysis control, hiding only the railings changes 5,091 pixels by more than eight
levels in the walkway crop at 288 dpi. On those pixels, RvtIO's RGB mean absolute error is 66.82 against
the saved native view and 27.39 against the view with railings hidden. Hiding the walkway slab itself
increases the error on the pixels affected by its removal from 20.75 to 98.29.
With native cast shadows disabled, the dark rail outlines remain. Solar studies draw the projected planar
rail edges and the silhouette edges of decoded cylindrical rails at the full saved pen width, testing
their depth against opaque geometry. In the supplied A101 PDF, this lowers walkway RGB mean absolute
error from 14.10 to 9.43 at 288 dpi.
Roof-hosted windows in a solar study draw the saved planar frame and opening edges at the full
projection pen width. The strokes follow the decoded face boundaries and share the depth test with
opaque model geometry. In a native A101 control, overriding the skylight's projection pen recolors the
frame. Turning off model edges removes its dark outline even though the glass remains visible.
In the supplied A101 PDF, the RGB mean absolute error in the skylight crop drops from 10.90 to
7.57 at 576 dpi.
To include Revit's full rendered study, export and crop the viewport image above its title, then supply the image
and its sheet bounds to the composer.

```text
rvtio print model.rvt sheets.pdf --all-sheets --viewport-image ID X Y WIDTH HEIGHT image.jpg
```

`ID` is the placed viewport's element id. X and Y measure from the lower-left corner of the output sheet in millimetres.
The width and height use the same units. The API is `SheetComposeOptions.ViewportImages`. The supplied image
replaces the generated model image. The analysis viewport title comes from the RVT in both cases.

The option may repeat for different viewports. It needs `--sheet` or `--all-sheets`, and it is refused with
`--all-views` and the listing options. The ID must be unique, the width and height positive, the coordinates finite
numbers and the path not blank; a violation exits with code 1 and the usage text after a message about the option's
arguments. The file must be a JPEG of at most 64 MiB, and the viewport must be on one of the printed sheets; a violation
exits with code 1 and a message that names the viewport by its ID. All of these are reported before any page is
composed. A file that cannot be read exits with code 2 and `Cannot read viewport image <path>`. The PDF output path
must not be one of the images.

## Rendering views

A rendering view (a 3D view Revit rendered) prints its image: Revit stores the JPEG in the block of the image symbol's
type (class 0x0890), the reader finds it among the partition streams and the PDF writer embeds it with the DCTDecode
filter without decoding the picture. On sheets, a rendering is centred at its stored viewport offset and sized by
the image symbol's paper dimensions and the placed instance's scale. The default size and title block clearance
apply when the file's dimensions are unavailable.

## Printing a site plan

A view named "Site" or "Site Plan" draws the terrain, contours, building outline, plants, entourage and the
authored straight and circular property boundary segments. The segments follow the same rotated view basis and crop
as the terrain and keep their full extent when surrounding terrain is discarded. Plant tags use the schedule type
marks (T1, T2, ...). The sheet includes the north arrow and planting schedule.
Placed terrain, planting and entourage respect the site view's saved element and category visibility.
Opaque site viewports draw white wall footprints over terrain and ground shadows.
Walls below the saved cut plane use the projection pen and, when available, the closed top-face outline.
Where that outline coincides with the terrain perimeter, the common span uses the wall stroke.

Cropped site viewports use the saved crop for the extent of the model. They draw stored primary and secondary
contours from placed terrain surfaces with their Object Styles pens. Supported contour labels use the stored
anchor, direction, text size and project length format. Planting instances use their saved insertion points.
RPC planting with a saved model height uses a circular plan mark with a radius of 27.5% of that height.
The rim prints as a continuous curve. The 16 spokes use the shared profile measured on the Revit sample
export and follow the saved view basis. On A101, drawing the rim as a curve reduces grayscale error
around the 16 rims by 2.89% at 288 dpi compared with the previous 64-segment outline.
The saved 1:200 pen widths for the native Site view are 0.10 mm for pens 1 and 2 and 0.18 mm for
pen 3. Revit's Presentation PDF gives the corresponding rim ink widths of 0.2675, 0.2675 and
0.5010 pt when integrated across clean radial samples. The supplied PDF gives 0.2591 pt for pen 1.
The native Site DXF at 1:200 uses an analytic circle at 27.666% of plant height and slightly different angles.
In the supplied Revit PDF, the darker centre of sampled spokes is closer to the PDF-derived angles.
Across the 16 RPC marks, using the DXF geometry in the printer raised the 360 dpi grayscale mean absolute error
from 18.52 to 20.99. The two sampled RVT family-symbol display blocks decoded as crossed mesh panels
without a supported horizontal line projection.
Planting without RPC metadata retains the bounds-based mark.
In lit elevations the saved RPC insertion point controls where the plant casts shadows. An RPC whose
insertion point is in front of the view plane can shade the terrain and visible RPC foliage, including
receivers whose own insertion point lies in front of the plane when their saved outline reaches it.
A displayed proxy wholly in front of the plane still uses its own facets for self-shadowing.
In the South elevation, hiding the foreground maple in Revit removes its shadow from branches of
the adjacent locust. The restored shadow reduces the grayscale mean absolute error in that group
of trunks and branches from 14.59 to 8.58 at 288 dpi.
Cast shadows follow the plane of a wall face when it is oblique to the view and faces the light, including
inclined wall tops. Elevations and opaque overview sections ink front-facing planar wall tops through the same
projection and visibility pass as other wall edges. With an exact element table, elevations and sections skip wall geometry owned by a
family definition and draw its placements from the model.
Planar mesh facets of placed structural foundations receive model shadows from surfaces whose saved
graphics appearance explicitly specifies opacity.
Supported planting tags use the family frame and label, the type mark, and the saved head and leader offsets.
Supported line-and-arc annotations such as the north marker use their family curves, pens and saved placement.
Coarse and medium site plans draw supported electrical and site equipment from saved top-view symbol curves
and masks. Masks cover terrain contours. Horizontal electrical equipment masks receive cast shadows at
their saved elevation. The ground behind them has its own shadow projection. Visible site
equipment with a supported symbol can also cast shadows from its placed model faces.
Coarse and medium site plans also draw saved plumbing symbols. A line-only symbol can extend over a
body below the view range when its own lines lie within the range. For these symbols, site shadows use
the placed model faces with top-view visibility. This preserves the small shadows of the exposed tank
fittings on A101.
Opaque site plans retain a supported door's saved leaf lines and swing arcs below the cut plane when the
door is in the view range and has a single symbol without a cut-height restriction. The symbol follows
the site's rotated view basis and uses the door projection pen. Visible roof surfaces can cover it.
When the top of a placed generic model is a circular cap with two matching saved semicircles, the site
plan prints its analytic rim where it is visible above other surfaces. The placed geometry also casts
shadows in the supported site lighting. The view range, crop and saved visibility apply.
When surface patterns are enabled, the visible horizontal tops of walls in the site view range can print
their saved black drafting grid with one continuous line family. Spacing stays fixed on paper, and the grid
follows the paper axes even when the site is rotated. Opaque surfaces above the wall clip the hatch.

Property boundaries fit their line pattern between the segment ends, with equal terminal dashes. The site
viewport draws them over model surfaces and clips them at the model crop. Supported segment tags use the
saved anchor and family label offsets. Quadrant bearings in degrees, minutes and seconds
use the active project location. The displayed distance of a curved segment is its chord length, and its label
follows the tangent at the saved anchor. Distance labels use their family's explicit unit format.
A site view that hides the Property Lines category, the segments' own category or a segment prints neither the
boundaries nor their tags.

Opaque hidden-line site views print roofs within their saved view range. The boundary and skylight openings
come from the model face loops. Visible roof windows project their saved opaque frame faces with the
window projection pen and cast shadows. Framed glazing uses its own depth for the white hidden-line fill.
Glazing with no projected frame uses the roof opening as the fill boundary.
Where the view shows surface patterns, continuous model grids
use the face's saved pattern placement, with the face loops clipping the ink around openings. With relative lighting and a level
ground plane enabled, the saved sun angles project the roof shadow onto that plane at the view's shadow intensity.
The site view also projects horizontal treads and landings from visible placed stairs within the saved view
range. Nearer model and terrain faces clip the projection at their local depth. The visible stair surfaces
retain their cast shadows and use the saved projection pen for their outlines.
Visible horizontal slab tops use the same depth and shadow projection. The hidden-line glazing of roof
openings masks surfaces below the panes.
Placed top rails use planar faces from the visible railing's native geometry. The projected outline joins
the top faces, and their solid faces cast shadows onto the visible model and terrain.

## Printing an elevation

`rvtio print project.rvt elevations.pdf --view South` prints an elevation from the 3D geometry: every planar face of the
model (walls, floors, roofs, columns, windows and doors) is projected on the vertical plane of the view and painted
white from the farthest to the nearest, so nearer mass covers what stands behind it. Only the shared edge set is
inked: an edge two coplanar faces of one category share is a triangulation diagonal inside a flat surface and is left
out, every other edge is drawn once, and what nearer mass hides of it is left out too (see line hiding below). Of the
edges that project onto one another, the one nearest the viewer stands for all of them: a face between them can hide a
farther one, and with it the only stroke. A joint between two flat facets of one curved surface is not an edge of the
model (the two halves of a cylinder are one surface), so it inks only where the surface turns away from the viewer.
Coplanar faces of two categories are two surfaces, and the seam between them is inked, as Revit inks the jamb of a
floor opening that runs flush with the walls of a shaft. A sweep joins the host it runs along and leaves no seam: a slab
edge on a floor or a foundation slab, a wall sweep on a wall, and a fascia, gutter or soffit on a roof. Only the slab
edge on a floor was compared with Revit.
The curved patches of an element's own cylinders are not projected, except those of piles and columns, and those of
pipes, pipe fittings and flexible ducts in a Fine shaded electrical section or a Fine Hidden Line mechanical or
electrical section: the face a patch was cut from marks the surface it belongs to, as the mesh marker of a placed
facet does, so a pile inks as the two silhouettes of its cylinder. Every facet of a round part of a structural
foundation, column or framing member that faces the view takes part, however narrow and however steeply it turns from
the view plane, so that the joint where the surface turns away is found at the full width of the part; the two halves
of a cylinder are one surface even when the file stores their radius and origin differing in the last bit.
A rail of a railing that runs along a curve is a surface of revolution, kept as facets too small to ink one by one.
Its facets that are turned one way are joined on the page and only the outline of the whole is drawn. Each line is
hidden by what is nearer than the facet edge it follows. Where one bent part of a railing passes in front of another
bent part of it, the two are outlined as one.
In patterned elevations with cast shadows, a round pile entirely between the view planes uses the tangents of
its saved analytic cylinder when both caps match it. The pile has one continuous fill and a shadow receiver
at the cylinder axis depth, so adjacent facets leave no seams in either fill.
Floor faces in a lit elevation cast shadows when they extend above the ground level saved in the view's sun
settings. Floor faces below that level still project and hide geometry behind them.
When two opaque wall faces overlap in a lit patterned elevation and either is oblique, the comparison uses
their saved planes at each projected point. This keeps the wall and its shadows visible where it is closer to
the view and preserves openings in the covering wall.
On a sheet, the projected model of an elevation or section viewport leaves out the categories its view hides, as
saved in the file: their elements neither print nor hide other lines. Levels and grids are drawn separately and
follow only the view's hidden elements. A section with a decoded crop prints visible standalone and system
reinforcement from its saved model paths. The view's near and far planes and crop trim the paths, and the
model diameter and projection pen determine how the bars print. Printing an elevation on its own, with `--view` or `--all-views`, reads
neither the view's hidden elements nor its hidden categories (its phase and design options do apply, see
[Phases and design options](#phases-and-design-options)). With an exact element table, every path, the isometric
stand-in for a 3D view included, leaves out the Mass and Mass Form records that a family owns: they define the family
and are not placed.
Cropped elevation and section viewports print horizontal, leaderless electrical equipment tags
with a single Panel Name label. The saved three-dimensional head is projected on the view axes
and clipped to the annotation crop. The panel supplies the name and the tag family supplies
the text size and alignment. Type-dependent tag outlines still need display support.

Structural section viewports print supported centered framing, column and foundation labels.
The label uses the saved type and family parameters, prefix, suffix, spacing, wrapping and orientation.
Straight vertical leaders use the saved attachment offset. Elbowed vertical leaders use their stored elbow
and the projected boundary of the target. Elbowed horizontal leaders also use their stored elbow. When
the saved head offset identifies the center of the target bounds, the leader attaches to the bounds
face selected by the dominant view direction from that center to the elbow. The annotation crop omits
labels that cross its boundary. Straight horizontal leaders and type-dependent family outlines require
separate support.

Cropped sections and elevations project supported linear dimensions onto the saved view axes.
Continuous chains set to Equality Text repeat the style's saved label on each segment and keep
the saved witness and tick geometry. Equality formulas and alternate numeric units remain unsupported.

Wireframe, Hidden Line and Consistent Colors sections and elevations (the saved section view kinds 0, 2 and 3,
with an opaque, hidden-line-removed display) print saved solid foreground patterns for structural framing
and columns. Projected faces follow the view's surface-pattern setting and use the material's surface
pattern color. The rst_basic S206 elevations are Hidden Line views of this kind: their columns print as solid
dark-red faces, which dropped the sheet's gray error from 1.87 to 1.38. Closed cuts of single-material members use the separate cut pattern color. Per-view
graphic overrides for these patterns still need decoding.

A view saved at the Medium detail level draws a structural column or framing member with the geometry the member has at that level
(the Fine level adds the fillets and the cleats of a steel section; the Medium solids are plain extrusions), where it drew the Fine
geometry before. The reader keeps that geometry beside the Fine one when the member stores alternatives for it, and a view at the
Coarse or Fine level reads the Fine one. The planar end face of a framing member with a saved hole (the end of a tube) clears the hole in
the fill and no longer covers what lies behind it.

An elevation or section also draws the lines a framing member or column family shows at the view's detail level from every direction
except along a few of its own axes, such as the webs of an open web joist at the Medium level, where the member's solids are only the
two chords. The faces of the member itself hide such a line where they stand in front of it, as they now do every line a family draws.
A joined or cut member takes these lines like the other lines of its family: from the graphics it keeps for its cut, or else from
its symbol.

A serialized Face whose GInfo flags lack the active bit (0x80000; 0x8204 is what remains of a Face after a cut) is an earlier state
of its solid: elevations, sections, details and shaded views leave it out. A framing member that ends at a column had such a closed
stub of its end beside the column, which a detail of the connection drew as a plate the reference does not show. The faces stay in
the geometry for the other consumers, and a face whose flags are not known (placed from a nested symbol) is drawn. Plan views
still read every face.

A Consistent Colors section also keeps the join of a flat face and a curved facet out of the drawing when the facet is one the
drawing leaves out (a curved surface with no analytic cylinder, or a sliver thinner than the page can show). The fillet of a steel
purlin is a mesh of such facets, and the flat face beside it used to ink its edge at every skipped facet as a line across the
fillet. The edge is not inked where both faces turn toward the viewer and their normals differ by less than one facet step (a
dot product of 0.85 or more, the rule that already merges two drawn faces); a crease, the silhouette of a round and the other
visual styles keep their line.

A section saved with the Consistent Colors style (`m_surfaces` 7) differs from Wireframe in three more
ways, measured against the native rst_basic S201 Longitudinal Section. Each visible face without a solid
pattern is filled flat with the material's shading color (the saved material color, for materials that
use no render appearance and no transparency); a solid surface pattern of structural framing or columns
still wins. Projected edges use the projection pen of their own category (0.18 mm for Structural
Framing at 1:50, against 0.25 mm for Walls) in every section, whatever its style; an elevation keeps the Walls pen. The joint
between a tessellated fillet facet and its neighbour is not inked: the file stores fillets as quads
with their own normals, and Revit prints them as one smooth surface. The category pens are limited to
these views because applying them to every section improved the electrical sheet M601 and worsened
E301; which categories explain that is still open. Remaining differences on S201 are the fill order
at the column tops, hairline seams between brace facets, and the circular hollow section cut, which is
drawn as a 10-sided grey fill where Revit prints a ring with a white bore.

A basic wall type stores the fill it takes in a Coarse view in its compound structure
(`m_coarseScaleFillPatternElemId` and `m_coarseScaleFillColor`, the color as a BGR integer). The reader
keeps both for a single exact BasicWallType block, and a Coarse section prints the cut of each wall of that
type flat with the color when the pattern is a solid one. A type without a pattern stores -1 and keeps the
plain cut. The rst_basic S202 section "Section Wall2" is a Coarse view of a wall of this kind (solid pattern, color
0xC0C0C0): its wall cut prints solid grey, which moved the sheet's gray error from 1.93 to 1.72. Plans of
Coarse views are not covered.

The same view shows how Revit draws reinforcement at Coarse detail: a bar along the view is one line of the
Rebar projection pen on its axis, and a bar cut across is a filled four-sided diamond with the same outline.
The other detail levels keep the outlined body and the white-filled circle. This moved the sheet from 1.72 to
1.64. Every stroke on the three native sheets checked (S101, S201, S202) has round caps and mitered joins, where ours are butt-capped. Setting
round caps for the whole page lowers the mean gray error of the 26 sheets from 1.070 to 1.068, but it changes
the content stream of every stroked page, and 26 tests that compare it fail, so it is not applied yet.

Bounded Coarse electrical elevations and Fine electrical sections with the saved Shading with Edges
display clip their model faces at the view plane and far bound. Architectural context uses white fills
and halftone strokes and retains its occlusion. Model edges use the weights and colors of their Object
Styles. Fine sections project the saved curved pipe, pipe fitting and flexible duct faces, including
small patches that form the silhouette and ribs.
A family of a category Revit never cuts stays whole where a Fine section passes through it, such as a
rooftop fan. It is outlined by the boundary of the union of its projected faces, and every facet of its
round faces fills it. Two facets of one cylinder or one surface of revolution (the halves the file
stores it in share radius, origin, axis and profile) join without a line where both are seen from the
same side; where the surface turns away from the view the joint is its silhouette. The side a facet is
seen from follows from its winding, corrected where the file winds one half the other way round. These
lines are hidden where they pass behind other faces, by their depth along the line. A family that
reaches past the far clip of the view is not outlined.
A section or elevation of the Mechanical, Electrical or Plumbing discipline whose Show Hidden Lines is
By Discipline or All, in the Hidden Line style or Shaded with edges, draws hidden lines where the document's
Mechanical Settings turn them on (`MEPHiddenLineSettingsElem`, class 2391: `m_drawHiddenLine`,
`m_lineStyleId`). The edges and family lines of ducts, flexible ducts, duct fittings, accessories and
air terminals, pipes, flexible pipes, pipe fittings and accessories are drawn with the projection style
of that line style where only faces of another element of these categories hide them; where any other
face, a stair or furniture in front of them too, hides them they stay hidden. The end face a section
cuts through a duct, which lies in the section plane, hides what stands behind it without a hidden
line, as the reference prints it; a pipe the section cuts has no such face yet. The rise or drop symbol
at the end of a duct that a Medium or Fine section sees end on is the duct's: its own faces do not hide
it, and where an air terminal or another duct or pipe in front hides it, it is a hidden line too. Where
that end meets the back face of a duct in front, as an open end against a riser the section passes
through, the reference hides the symbol without a hidden line; that case is still drawn as one. A facet
edge without a depth along it, which is kept or hidden by what is in front of its middle, never becomes
a hidden line, nor do the single lines of pipes and ducts at Coarse detail: no element is known for
them. Where an
edge passes from sight behind the outline of such a face, the hidden line keeps the inside gap of the
settings (`m_insideGap`) away from that outline and the visible rest of the edge the outside gap
(`m_outsideGap`), both lengths on paper measured square to the side of the outline it crosses, as
far as that side and the circles of the gap about its ends reach, and never past the hidden or
visible stretch the gap belongs to; where two sides of the outline meet there, the steeper one
counts. The end of an edge that the service hides whole keeps its corner. The single-line gap is
read but not drawn, and plans draw no such lines yet.
Visible HVAC zones use sections of their saved spaces. Coarse elevations use rectangular space
sections. Fine sections also follow closed outlines with horizontal and vertical sides, including
steps between floors or ceilings. A unique matching room-bounding wall can set a vertical side at
its mid-plane even when it covers only part of the side. Floors and ceilings set a horizontal side
at their mid-plane when they span it. Authored limits and sides without a matching bounder keep
their stored coordinates. Adjacent spaces of the same zone share a perimeter, clipped to the model
crop and drawn with the zone boundary's Object Style.
In Coarse electrical elevations, straight pipes parallel to the projection plane print from their
saved axes through the halftone architectural context. Facing elbows use the saved family strokes.
Verified reciprocal
end connections to tees, straight transitions and edge-on elbows place the supported drop marks and
shorten the adjoining axes using the saved pipe fitting annotation size.
With surface patterns enabled in these views, front-facing wall faces print their saved continuous
model patterns in halftone. The pattern uses its authored position in model space and leaves the
decoded face openings clear.
When the view saves ambient light at 30 and sunlight at zero, front-facing equipment and duct faces
without a face or category material use the neutral shade from Revit's default service display.
The building services remain visible through the halftone architectural context: mechanical and electrical
equipment, ducts, flexible ducts, duct terminals and accessories, pipes and their fittings, electrical fixtures,
lighting fixtures and lighting devices paint over the context behind which they stand, and its faces neither hide
nor clip their edges.
In Coarse electrical elevations, straight ducts parallel to the view plane print their saved axes.
End-on rectangular ducts use the decoded face at the near end or at the view plane when the duct
crosses it. The corresponding Rise
or Drop line style inks the rectangle and its diagonal marks. The system type that a duct stores names
the marks: both diagonals for a cross, one for a slash or a backslash, none for No Symbol or an
outline. The filled variants print without their fill. A duct whose symbol is missing or is another
shape, such as a wye, gets one diagonal, and the second one when its connectors have a resolved flow
direction. Duct fittings use their saved Coarse
strokes and projection styles, clipped to the view planes. Verified connections to right-angle elbows
and horizontal taps set axis endpoints from the saved fitting annotation size. Vertical taps with a
rectangular branch draw from the host axis using the saved branch width and fitting length.
Flexible ducts in these views use the Hermite spline of their saved drive curve, with the
Flex Ducts projection pen. The spline follows the near and far planes of the view and its
projected strokes remain visible through the halftone architectural context.
Medium and Fine sections keep the bodies, except that a rectangular duct seen end on shows its end, filled
like any other face, with the same rectangle and marks, whether the section cuts it or it lies beyond. A line
that coincides with the outline of that end, such as the outline of the fitting behind, still prints. A section
does not cut ducts, so one that the section plane passes through keeps its whole body. The cut end of a cable
tray prints its end, its outline and both diagonals in the line style and color of the tray's rise symbol
subcategory. Outside mechanical and electrical views, the building in front hides these marks. A duct behind
another duct prints the dashed hidden lines described above where the view and Mechanical Settings show them.
Coincident modeling collapses to one line (a railing family drawing one board four times): parallel edges within
50 mm of depth and of about the same length that would print as one stroke ink once, keeping the nearest. They
print as one stroke when they are closer than their pens (in an elevation the mean of the projection pens of their
own categories at the view scale, in a section the Walls projection pen, 10 mm at 1:100 in the sample) or within a
millimetre, and never farther apart than 50 mm. A short edge on a long one stays, lines farther
apart in depth stay, and staggered layers stay. The isometric massing that stands in for a 3D view applies none of
that view's crop or visibility; there two edges more than a millimetre apart in depth still collapse within 50 mm
even when they would print apart. Where two elements are cut along one line at one depth, the heavier cut pen
prints.
Windowed details skip this and keep every fine construction line. Fine sections retain separated
projection edges from the same visible door frame face and add them after model-edge selection.
Line hiding works in two ways. In an elevation or section view, and in the isometric stand-in for a 3D view, an edge
whose depth along its length is known (it lies on a flat face, or stands at one depth) is cut to the stretches that
nearer faces leave visible. A flat face counts at the depth it has beside the edge, never outside the depths of its
corners. It takes a stretch only where it comes to stand more than 1 mm in front, and the cut falls where the edge
passes behind it. A see-through face cuts no stretch: it hides an edge whole or leaves it whole, by the older rule.
That older rule judges a whole edge at its midpoint, with a face counting at its nearest corner (a wall end turned
away from the view still covers what stands behind it). It still serves edges whose depth along their length is not
known and the edges of tessellated surfaces other than structural framing: such a surface still inks some facet
joints, and the older rule hides some of them. Under both rules a point on the boundary of a nearer face counts as
inside (half a millimetre): stacked wall layers and window frames project
onto the silhouette of the mass in front, and the reference draws that silhouette once. A window or door edge
can show through the wall identified by the insert's stored host ID. The host wall supplies the reveal
edges around a rectangular wall opening. The opening volume itself does not cover equipment or add
outline strokes. A skylight can show through the
decoded opening of its host roof face. For the host roof, depth is measured on the face beside the projected
edge (at its midpoint under the older rule), so a nearer corner elsewhere on the slope cannot hide the window frame.
Other roof faces can still hide it. A roof face also leaves the lower edge of its own opening visible through
the opening. Fine sections, opaque overview sections and elevations that see the glazing edge-on keep
coincident skylight edges at their model depths through occlusion.
Opaque frame faces hide farther edges and transparent glazing usually leaves them visible. In opaque overview
sections, a pane that reaches the cut plane hides the edges of its own frame behind it. The glazing edge stays
visible where it runs along the projected boundary of a frame bevel. The visible edges are then merged in
projection. Other inserts use a 500 mm clearance for their own faces to keep inset frame details visible.
In ambient-lit Hidden Line overview sections, front-facing faces in the saved window glass subcategory
use the neutral 253/255 base measured in Revit 2022 with the windows isolated. The face painter uses
the frame's saved inner rings to expose the panes. The linework uses the existing frame opening and
depth rules. In the architectural sample, the surrounding model darkens this base to 251 or 249.
Material color and material transparency controls preserve the default tone. Hiding a window or
setting its view transparency to 100% exposes the backing in Revit.
Terrain shades these panes through the same section-plane projection used for walls. In the architectural
sample’s Building Section, hiding topography lightens the first three panes by about 3–4 sRGB levels.
The glazing response uses the aggregate change from the four native pane controls and rounds solid
tones to the two-level steps observed in the export. Opening marks retain their saved fill pattern
and draw over the shaded pane.
Faces of other elements use the standard depth tolerance. At 1:100 and coarser, adjacent windows on the same host keep
their vertical junction when the incident faces project to opposite sides of it. Actual overlapping faces
still occlude. Elevations and sections omit viewport annotation geometry and skip discovered material,
constraint and reference plane meshes before projection. Native model elements that share the material
category are retained. Fine sections preserve
the distinct edges of cut stairs, runs and treads when consolidating coincident projections. In fine sections with
surface patterns enabled, an incomplete curtain assembly clears its fallback faces only over the corresponding,
face-on rectangular glass panes with decoded model fill patterns. Other cells keep the fallback geometry. Elevations and sections use the view's saved hidden element lists
before projecting model elements, datums and break lines. Fine sections clip projections at the closed,
face-on stair surfaces at their model depths and preserve the visible portions of partially covered edges.
In Fine section callouts, each verified closed stair solid also masks projection behind its cut at the
section plane. This leaves the exposed spans of railing uprights above and below the cut.
The model crop limits fills and occlusion. Cropped section edges retain their original face boundaries, so
the crop rectangle adds no model strokes.
Plants, topography and
site surfaces print as light shapes behind the building, the faded
context the reference export shows around an elevation (their faces of a few square metres, so the ground mesh does
not bury the building). Overview sections and regular fine sections with a usable model crop intersect the upper
terrain faces and print the visible grade line. Upright sections cut legacy topography 0.074140625 ft
behind the saved model section plane. Projected model faces and the
footprints of solid building pads hide the grade they cover. At 1:100 and coarser, elevations print the
terrain profile at the stored view plane. The foreground portions of elements that reach the view plane
can hide this profile. Elements wholly outside the view leave the grade and hatch visible.
Cropped overview elevations also draw visible folds formed by adjacent triangles of the placed terrain.
For terrain associated with a building pad, they draw perimeter edges shared by the generated terrain mesh
and its saved constraining surface. Nearer terrain, planting and building geometry clip those projected outlines.
Closed intersections through walls, floors, foundations and pads draw their cut contours at the elevation plane
and leave their interiors clear of the soil hatch. In elevations that show surface patterns, supported drafting
grids from the cut material fill the closed profiles. Rectangular cuts through layered walls and floors use
each layer's material. The view origin anchors the patterns in paper units.
Patterned overview elevations also draw the saved sloped openings of planar wall faces. The opening edges use
the wall's projection pen and follow the same visibility and crop as its exterior outline.
These elevations and sections hatch the ground between the profile and the stored poche base. The project
`TrueNorth` record supplies the base elevation and cut material. The material's cut pattern uses its decoded
continuous and dashed drafting grids and the saved cut-pattern color. The view origin anchors the grids.
On elevations, the hatch follows the visible terrain spans and continues under the
pad at its stored elevation. In sections, the fill follows the cut terrain and pad profiles. Where the spans
meet at a step, the soil below both profiles covers projected edges. Model faces clip individual hatch
strokes before PDF export. Overlapping and touching parts on the same hatch row
print as a single interval. The grade stroke is drawn over the hatch.
Where the viewport decoded an axis-aligned crop box, the drawing is filtered to its rectangle
at generation time (the scorer counts vectors, not the page clip), and levels, grids and the outline follow it. The
stored rectangle is origin-relative view feet (rvt-prt's viewer_frames), while the collected content runs in absolute
projected millimetres, so the filter offsets it by the view origin's projection; without the offset the frame lands
right but the wrong slice of the model is drawn (the stair viewport missed by 146 mm, the 1:20 detail by 365 mm).

Elevation, section and detail viewports on sheets apply the view's far clipping. The view stores its mode
(`m_backClipping`: 1 clip with a line, 2 clip without a line; 0 and -1 leave it to the active flag of the
far side of the crop box, and a set flag clips without a line), and the far side of that box gives the distance along
the view direction from the view origin, whether or not the crop region is on. Elements wholly past the plane are left
out, and faces that cross it are cut there, with their openings; without a line the cut stays open. A round column that
the plane cuts in front of its axis prints the width of that chord. A jogged section measures the distance
from the view origin for all of its spans. It paints the deeper spans first so the full stroke of a visible wall
or stair edge remains visible at the jog. Planting and other mesh outlines, billboard silhouettes, entourage
wires and the single lines of thin rails can still print past the plane when an element crosses it. A near bound the crop box saves in front of the view origin (a negative distance along the view direction) is the plane the view is cut at instead of the origin, so what stands between the two is drawn whole; a near bound at the origin or behind it is not read. 3D and plan views are not clipped this way, and printing an elevation on its own reads none of it. Which
shadows Revit casts from geometry past the plane was not checked: an element wholly past it casts none here.

A triangular entourage proxy that crosses the near plane of a section uses the whole placed mesh for linework.
Nearer facets of the same proxy hide the parts of each more distant edge that they cover. This reproduces the
visible wire mesh of the car in A104 Building Section, including the front silhouette below the windscreen.

In Revit 2022, through the API, the three values were set on a copy of rst_basic and each view was exported: they
are the values the file stores, 1 closes a wall cut by the plane with a vertical line and 2 leaves its edges open.
On the 68 elevation, section and detail views of the five samples, the rule gives Revit's mode on every view, and
the distance equals `VIEWER_BOUND_OFFSET_FAR`. Revit clips 29 of them, all without a line.

Sections with an orthogonal jog in the saved front-cut polyline project each horizontal span from its
own cut plane and join the spans at the saved jog. The end planes extend to the crop beyond the plan
symbol's end marks. At a shifted cut plane, the printer clips the parts of projected strokes that
coincide with cut strokes. Levels, grids and view-owned annotations draw once across the viewport.
The jog also supplies a projection edge where it slices through closed wall or stair geometry between
the two section planes. A solid that reaches the shallower plane at that height already belongs to
the ordinary cut. The jog edge follows the nearest part of the solid profile and the section's model
and terrain occlusion. In Building Section it closes the exposed ends of the timber wall and the
precast stair at the saved jog.

Elevations and sections can identify supported round datum heads from the saved family graphics,
including renamed families. The head symbol supplies the radius.
Level names and elevations use the label style and position saved in the head family, including opaque backgrounds.
Regular 12 pt Arial labels use the Arial layout at 384 dpi for the text box. Other supported layouts use
the embedded font's metrics.
Levels use the view's stored datum ends and leader points where supported. A right-only level override keeps
the model extent at the left. Cropped elevations limit that model end and default grid ends using the
paper-space datum margin beyond the model crop. A level with model extents uses its saved leader elbow and anchor.
In cropped opaque overview sections with the annotation crop off, supported right-only level heads
use the intersection with the full saved level envelope. The level type supplies the pen and dash pattern,
including for a level with a saved leader.
When those anchors agree for levels of the same type and projected envelope, straight levels of that type
with the same envelope use the shared head column. Grids use the saved vertical bounds or that
view's own endpoint overrides. In cropped opaque overview sections with the annotation crop off, a supported
top grid leader bends at its saved points and moves the head to the saved attachment.
Authored annotations can extend outside the model crop, and their dash
patterns balance the two ends. For sections with an active section annotation crop,
default grid ends are clipped using its stored paper offsets around the model crop. Unoverridden model levels in
cropped details keep the model crop margin at their ends when the annotation crop is active. The supported level
heads and top grid bubbles use their saved family sizes at the resulting endpoints.
Other heads and views without usable records use the existing fallback.

Boxed horizontal keynotes in cropped section views use the saved family frame and text label. Their free-end
leaders use the saved anchor, elbow and tip. The view's annotation crop and visibility control whether they print.

A cropped section or detail can show a child callout placed on another sheet. The child crop supplies the rounded
boundary with round-ended dashes and 1.5-point dots. The saved parent-view head point places the leader and tag. A bent
leader uses its saved elbow to set the first leg from the rounded boundary and the second leg to the tag.
Supported circular heads use the saved family label placement. The target viewport and its owning sheet supply the
detail and sheet numbers. A reference callout uses the marker's own boundary and leader, including when its target
is a drafting view. Its reference text uses the saved label on the view type and the saved position on the head
family. Callouts draw in saved viewer ID order. In the roof connection, the view-owned batt
insulation supplies its axis and width, and the computed break-line symbols supply the stretched break path and masking side.
The mask clips the covered model
and insulation strokes before they reach the PDF. A straight line drawn in a section, detail or elevation view prints with
the pen, color and pattern of its own line style. Invisible lines, and lines of a subcategory that the view hides, are left
out. Perpendicular wall cuts and horizontal floor and ceiling cuts use
stored drafting patterns in the matching material bands when both sides and the exact layer stack are available.
In opaque cropped details those bands also place the layer boundaries, including layers without a cut pattern.
Where closed wall and roof cuts share a boundary with material on opposite sides, the shared span uses the projection pen.
At a verified roof cut of a layered wall, the wall core's boundaries and hatches extend to the underside of
the roof core. The roof lining and the shared seam stop inside the wall core. Both core limits come from the
saved compound structures. The cut-pair step identifies the roof that cuts the wall.
When solid cut edges with different object-style pens overlap, the wider pen inks only the span contributed
by its source cut. The narrower edge keeps its own pen outside that span.
Sections at 1:50 or larger with a usable model crop use the same cut patterns through the regular section
projection path, including cropped stair sections. Opaque Fine sections also draw the saved ceiling layer
boundaries where the closed cut matches the total thickness of the compound structure.
A cropped Medium or Fine section at 1:50 or larger that is not saved with the opaque display style still hatches
the cuts of floors and walls: a host of one material layer takes that material's cut pattern, and the layers of a
compound host take their materials' cut-pattern colors. Views of the mechanical or electrical discipline keep a
third of each color, so a black pattern prints gray.
When decoded roof openings divide a layered roof into separate closed cuts, the section ends its roof
outlines and layer boundaries at the openings. For an oblique roof cut, the layer offsets are measured
using the roof normal projected into the section plane.
The site context in fine sections uses placed elements
and is clipped at the same section plane.
Cropped construction sections also cut and hatch the site.
The printed grade stays inside the model crop. The hatch uses the site material and clips around cut foundations.
Its stroke width comes from the Topography Surface cut pen at the printed view scale.
Upright sections and elevations that cut terrain use the inset terrain plane for the vertical faces of
legacy topography linked to a building pad. The terrain cut pen inks their visible spans at the view scale.
Nearer model cuts cover coincident spans of the terrain side. A detail view prints the side over the face
of the floor or slab edge that it runs along, as the reference does.
In opaque hidden-line construction sections, closed wall, floor, foundation, pad and layered roof cut
profiles use a white base. The base covers projected surfaces and clips the spans of model edges behind the cut.
Closed cuts of slab edges and beams cover the soil in the same way. At 1:100 and coarser, Fine sections with
surface patterns enabled also fill them with the cut pattern of their material.
In Fine sections the verified closed cuts of ceilings and curtain mullions also mask projected geometry.
The ceiling profile is traced around decoded openings, so those openings leave farther geometry visible.
In opaque fine and overview sections, an oblique wall face also covers coplanar floor-side edges that run
into the section within its visible interior. The wall face boundary and floor cut chords remain visible.
Material patterns and cut edges print above it. Faces with decoded openings preserve the projection through
the opening when the cut rings close. In aligned opaque fine sections, wall material hatches follow
those rings around junctions and openings. At 1:100 and smaller, a saved Fine overview section with
patterns enabled also draws the wall layer hatches where the cut rings close.
A perpendicular cut shows the stored roof layer boundaries
when the opposing faces match the total layer thickness. Two slopes that share a ridge join at the
intersection of their offset planes. The verified roof section supplies the white base and the bounds
of each layer's drafting cut pattern. A saved Fine view with an aligned model crop also enables these
roof layers at smaller print scales. A detail section prints the pattern in the 0.18 mm pen of its other drafting
patterns; the other sections print it in 0.1 mm. In a whole opaque building section, a projected roof edge remains
visible on the exact boundary of a nearer slope of the same roof when that slope supplies no outline.
Two shallow opposing slopes of a closed roof solid can also print their shared visible ridge with
the saved Roofs Interior Edges projection pen. The subcategory's visibility applies to that ridge.
The interior of the slope still hides edges behind it. The visible far silhouette of a front-facing
roof slope can print in an opaque building section with an open far cut, using its intersection
with the far plane and the same foreground occlusion as other projected lines. Straight wall sweeps
with closed saved solids can project the tangencies of their cylindrical folds between planar miters. The sweep's
front top crease also prints where it is visible. Curtain panels clip only the portions of these
strokes they cover. Distinct crown edges keep their positions even within one pen width.
For a tapered roof with a decoded variable layer and a closed cut
over a flat deck, the layers above it follow the saved top profile and the layers below it keep their
stored thickness from the underside. The remaining depth belongs to the variable layer. The outlines
and drafting cut patterns stop at the decoded openings. Roof layer boundaries print after the model
edges have been resolved. Nested rings and incomplete geometry use the fallback.
Opaque sections stop floor and ceiling cut chords at verified openings, at every detail level. The
visible back edge of the opening keeps its projection pen. Curved floor patches can be outside the
cut plane when the remaining faces provide the closed cut. Only the floor layers and the cut fills
of a Fine section depend on the detail level, since the opening is part of the slab's geometry.
In aligned fine sections, a stair with one decoded face material and closed cut profiles uses that
material's drafting cut pattern. The stair body's profiles supply the hatch once even when a modeled
landing shares part of the cut. Fine overview sections with surface patterns use the saved Fill Patterns
pen at the viewport scale for these cuts.
In the Building Section, the native DXF and RvtIO place the concrete pattern origins at the same point.
Revit's 300 and 600 dpi PDF exports can place the same hatch on neighboring raster pixels.
When two walls have the same single face material, a simple closed cut of one wall clips the interior spans
of the other's cut edges. The outlines and layer lines print at their own boundaries.
In opaque cropped details, view-parallel wall faces without openings clip horizontal wall projection edges
at their actual outlines when the whole face is nearer. The remaining spans use the verified source plane
to calculate depth at the new midpoint. An overlapping wall on the same plane then keeps the shared outline visible.
In cropped sections, the cut stroke covers coincident spans of farther projected lines when its pen is at least
as wide. Uncovered spans and lines with a saved view line style stay visible.
Overview sections and regular fine sections with a usable model crop use white base surfaces for a saved
opaque hidden-line display. Other fine sections use white surfaces when both saved shadow modes are off.
In regular fine hidden-line sections, upright projected sides of structural floors use a white base.
In Fine sections and callouts, topography contributes ground shadows and building pads supply geometry
for the cut and outline. Hiding the pad alone in the sample's Stair Section changes the tone of
the projected wall below the slab by at most two gray levels at the sampled points. Hiding its associated
surface lightens that wall.
For supported opaque floors, ambient shading combines nearby blockers with distance-weighted visibility
from the floor side to the section plane. Projected single-layer exterior structural walls sample terrain
toward the section plane. Where terrain blocks the opening, the wall uses the darker of its saved ambient tone
and local shadows. Boundary samples keep the tone continuous across the wall. For samples below its base level,
the saved section crop and depth to the cut plane bound the reach for local ambient occlusion.
When a floor lies wholly below the wall's saved base level, a nearer opaque face can screen its
edge-on ambient hits. In the sample's Stair Section, hiding the buried slab in Revit preserves
the wall tone immediately below it. The same test uses the closed section caps, including their
boundaries where an edge-on floor face meets the cut. On A105, this lowers the mean absolute gray
error in the wall crop below the right slab from 11.46 to 5.92 at 144 dpi.
When a projected end of a single-layer structural wall carries the finish of its joined wall, edge-on
blockers are excluded from its ambient shading. Terrain still contributes up to the section plane.
In opaque fine detail sections, projected vertical faces of single-layer exterior walls check the
visibility of edge-on ambient hits. Below the saved base level the face samples the placed terrain
toward the section plane while excluding edge-on local blockers. When a face crosses the level,
the lower portion gets its own shade image up to that level and the original geometry still supplies
the outline. On a wall face aligned with the view plane, each ray blocked by terrain contributes to
the loss of light through the section opening. The vertical soil faces around a saved building pad
also block those rays. In Revit 2022 controls with the wall isolated, restoring only the topography
darkens the exposed foundation, while restoring only the pad leaves it at the isolated gray level.
Changing sunlight or cast-shadow intensity leaves the sampled wall tone unchanged. For the sample's
Typ. Wall Section, hiding the terrain in Revit lightens the broad lower concrete surface by about
20 gray levels. At 144 dpi the revised
lower-wall crop's mean absolute gray error falls from 9.02 to 7.66.
Where the lower portion is partly covered, its ambient samples and the shade image follow the
visible projection after the nearer opaque faces and cut profiles are subtracted. Openings in
the nearer faces leave the backing exposed. This keeps the narrow exposed strip next to the
adjoining wall independent of shading computed on the covered concrete. The lower-wall crop's
error falls further to 7.06 at 144 dpi. On the narrow strip the gray error at 288 dpi falls
from 19.76 to 11.75.
With the vertical soil faces included, the right retaining face's mean absolute gray error at 288 dpi
falls from 10.06 to 7.55 against the supplied Revit PDF. The adjacent strip rises from 7.85 to 8.14.
West, Building Section and A103 have identical raster content before and after this shading pass.
Regular fine sections retain the projected vertical terrain faces beside building pads, including small
triangles within the view crop. Distance-weighted ambient shading includes the terrain toward the section
plane. The ambient texture carries sampled tones to the edge of each triangle.
In patterned elevations, an upright at the join between a rounded structural column facet and its flat side
is clipped where nearer faces cover it. The visible span continues below the occluding face.
A regular fine section uses verified closed wall cuts to mask backing fills, patterns, and edges.
Separate cut profiles above and below an opening leave it clear. Fine section callouts also mask
projected content behind verified closed floor cuts.
Fine overview sections also use verified closed wall profiles as cut masks. A through opening
that divides the cut into separate closed regions stays clear between those regions.
When the saved view shows material patterns, the layer boundaries of those walls follow the decoded
compound structure and stop at openings.
Section cut pens, model edges and material patterns are handled independently of the surface colour.
Opaque overview sections project specialty equipment and furniture systems whole when their saved
Object Styles define a projection pen with no cut pen. Saved face openings contribute both their
visible rims and openings in the occluding surface.
Fine sections with opaque hidden-line display and surface patterns enabled print supported drafting grids on the
faces that name their material. In a cropped model section, each continuous line uses the saved spacing and
view origin, and the face clips the combined vector fill. This keeps line positions independent of the PDF
reader's repeated-cell placement. Dense patterns and detail windows use a reusable PDF tile. Regular fine
sections use the saved widths for supported surface pattern pen categories at the view scale.
Fine sections print the dashed drafting grids of a wall material (the structural sample's "Sand - Dense") on
front-facing planar wall faces without openings, in the saved pattern colour and with the surface-pattern pen of
Walls at the view scale. A face parallel to the view anchors the lattice at the view origin. A vertical face turned
away from the view holds the pattern in its own plane, so the lattice is compressed along the view's horizontal by
the cosine between the wall's direction and that axis, and starts at the foot of the perpendicular from the view
origin on the face plane. Both rules reproduce the dash positions of the reference to within 0.05 pt in two sections
of different scale. One reference section inks the same pattern a little lighter than its saved colour (a grey of
0.55 instead of 0.47); no saved setting explains it, so the print keeps the saved colour.
Overview sections also print continuous drafting grids on front-facing planar walls behind the section
plane when the view shows surface patterns. Face openings trim the grid and nearer geometry covers it.
The sample's Building Section, Stair Section and Main Stair Detail use the wood cladding's 3 mm vertical grid. On an otherwise unpatterned planar wall face, a saved paint region
can carry its own continuous drafting grid. Its boundary and the face openings trim that grid, while the
full parent face supplies the solid geometry. The Stair Section also draws its nested Main Stair Detail callout using
the saved boundary, head and sheet reference.
Elevations and sections that show surface patterns also project a supported roof's continuous model grid
using its saved face axes and origin. Skylight holes interrupt the grid. Parallel opposite faces of a closed
roof shell use their relative plane depth to keep the interior skin behind the patterned exterior.
In lit overview elevations, the projected roof face clips the fills and shadows of walls behind it, including
sloped wall caps. The roof's decoded openings leave the exposed wall surfaces visible.
A curtain assembly with every native panel resolved prints the placed panels, doors and mullions.
In an overview section across a straight curtain wall, the placed glass and mullion cuts replace
the fallback wall cut when their visible profiles cover its full height. Parts in other cells can
remain unresolved. A gap in the cut profile keeps the wall fallback.
Openings from the inner loops of walls and elevation frames apply to both fill and edge visibility. Glass faces use their
saved model pattern placement and material's dash grid, with the same instance transform as the face.
In opaque overview sections, a curtain pane with decoded face depth clips the portions of projected wall edges
that lie behind it. Patterned overview elevations also use the pane depth when clipping horizontal edges of
oblique walls, horizontal projected slab edges, and vertical wall ends that extend below a floor cut.
In the sample's East elevation, the pane covers the slab edge while the level datum remains visible.
In opaque fine sections, curtain panels clip projected electrical equipment edges at the pane boundaries
using the stored face depths.
In regular fine sections with the saved opaque display and ambient shadows enabled, curtain
panels cover geometry behind their glazing. Their printed tone uses the pane material and the view's saved ambient intensity
with local ambient shadow sampling. Other supported glazing blends visible backing surfaces in model depth order
within the pane.
In a Revit 2022 control on the lower Stair Section panel, changing the glass graphics colour
or material transparency left the Hidden Line rendering unchanged. A 100% element transparency
override exposed the same backing as hiding the panel. Hiding the terrain lightened eight sampled
points on the pane by 43 to 47 grayscale levels. Across those points, hiding the main surface
raised the median tone by 33.5 levels in Revit and by 5 in the model-space ray trial. Hiding the
pad-associated surface raised it by 10 in Revit and by 37 in the trial. The decoded upward-facing
model triangles for both surfaces matched those returned by the Revit API to five decimal places
in feet. At three heights, sampling the upward-facing triangles of the Revit section mesh gave the
same ray visibility counts as sampling the decoded model. Including the section mesh's cut caps increased the main
surface's coverage but left the pad-associated surface dominant in the trial. Raising the main terrain
by four feet in Revit darkened the pane by 15 to 18 gray levels at the sampled points. Lowering it
lightened the same points by 13 to 20 levels. Moving the pad-associated terrain by the same amount
preserved the sampled tones.

A saved surface transparency override on a glazed curtain panel in a regular cropped Fine Hidden Line
section blends the neutral pane tone with the visible backing and lightens the strokes seen through it.
The element setting takes precedence over the category setting. Native controls show blending at both
21% and 22%, with the pane outline and glazing marks visible at 100%.

Regular cropped fine sections with the saved opaque display exclude model geometry in categories hidden in that view.
In regular fine sections, closed stair solids supply cut masks as they do in fine callouts. A projected
edge that recedes from the section plane is clipped inside the cut tread or riser. The cut boundary
and projected spans outside the closed solid keep their usual strokes.
In every elevation and section, when the project element table has been read exactly, geometry that places nothing
stays out of the drawing: records discovered outside the table, which are loaded family content or records the
document no longer holds, and family types, whose geometry is in the family's own coordinates.
A category Revit never cuts, one whose Object Styles hold a projection style and no cut style (furniture, specialty
equipment, plumbing, electrical and lighting fixtures among them), draws every section line with the projection pen.
Model groups are excluded, because their members keep their own categories. The section plane still clips these
elements, which Revit prints whole.
Opaque fine sections with an exact element table project placed family instances and skip geometry directly owned by a family definition.
Other sections and elevations also skip definition-space extrusions when the saved family and symbol
ownership leads to a resolved placed instance. Fine sections outside the callout path and overview
elevations and sections use fill-pattern definitions for material graphics and exclude faces attached
to those records from model projection.
A sloping wall edge at constant view depth keeps the spans outside closer opaque planar faces in
regular sections and callouts. Visibility is resolved in model face order before painting the
fills from far to near.
The painter orders faces by the mean depth of their corners, which is not reliable for an inclined face with
unevenly spaced vertices: an inner flange face of a tilted steel column, whose outline carries many more vertices
at one end, can read nearer than the front flange it lies behind. A planar face turned away from the view therefore
takes the depth of the farthest face of its own element, behind every face of that element that faces the view, and
keeps its own depth only when the material is transparent.
Round structural column shafts wholly behind the cut use the analytic cylinder of the placed symbol when its facets match.
The silhouette carries supported drafting surface patterns. Fine sections also use the saved material colour.
Opaque overview sections with surface patterns use the same silhouette. When the project element table is exact,
these sections use placed structural columns, casework, furniture, plumbing fixtures, speciality equipment and
structural foundations. In cropped overview sections, nearer placed terrain clips projected building pad and structural foundation faces
and the projected edges of building pads, walls and structural foundations behind the cut.
The printed terrain uses the same placed facets clipped at the section plane. Small facets inside the crop
fill gaps in the background, and the cut profile and hatch still draw over the projection.
In cropped opaque Fine overview sections, a floor with a complete closed solid and a single verified cut
ring also masks deeper projected geometry inside that ring.
Overview sections retain coincident stair edges at their original depths until visibility is resolved.
Stair and railing projections compare their depth with the depth of a planar wall at the sampled point
on each edge.
Horizontal tread edges also use the sampled depth of oblique vertical stair faces in the same native
assembly. The serialized owner connects the parent stair with its placed runs and tread components.
Opaque overview sections draw the projected silhouette of supported placed assemblies with one native revolved
mesh and closed solids wholly behind the cutting plane. Nearer opaque faces and cut masks clip the silhouette.
Planar furniture faces in opaque overview sections use their saved inner rings as openings in both the fill
and the occlusion mask. The model's opening rims use the projection pen and remain subject to foreground
occlusion.
Regular fine sections outline placed specialty equipment made of multiple native revolved meshes when the
decoded shells are closed and lie behind the cutting plane. Edge-on auxiliary faces are allowed. Nearer faces
clip the outline, and the individual facets of the equipment do not add seams.
Fine overview sections retain small view-aligned planar faces of placed specialty equipment when all
decoded shells are closed. The normal visibility pass clips covered details. This prints the microwave
controls and the raised marks on the appliance fronts in Building Section.
At fine detail, these overview sections draw the layer boundaries and saved material cut patterns of supported
closed floor sections. Rectangular compound cuts follow the layer thicknesses from the floor type; a layer the type
marks as variable (tapered insulation) takes the thickness the cut leaves after the fixed layers.
Regular opaque sections with the saved Fine detail level also draw the layer boundaries of verified closed floor
cuts. Their material bands and boundaries follow the section profile through the full floor thickness.
View-aligned wall faces at the same depth with matching type and material mask projected edges through their
interiors. The section checks the trimmed spans against closer geometry.
Nearer opaque wall faces aligned with the view also mask the covered lengths of sloping railing edges
parallel to the view plane.
Edges at constant depth behind the whole shaft are clipped at its silhouette.
Closed floor, building pad and supported stair cuts cover projected surfaces and edges behind the cut.
In opaque fine section callouts, verified closed wall cuts also cover projected fills and ambient shading.
Saved openings in those walls interrupt the cut strokes.
In callouts with the saved Fine detail level, a butt join between coplanar wall faces omits the shared
projection span when the faces lie on opposite sides of the seam. The exposed parts keep their projection pen.
The cut draws the boundaries of supported saved wall layers. Regular opaque sections with the saved
Fine detail level use the same layer boundaries for verified closed wall cuts. When a through opening
divides the wall section into disjoint closed cuts, the layer boundaries stop at the opening.
At a saved roof cut pair, the wall and roof core junction uses the closed wall profile that shares the
cut seam with the roof. Other closed profiles of the same wall keep their own layer boundaries.
With ambient shadows enabled, upright opaque slab sides parallel to the view plane print at the neutral
projection tone. These faces still contribute to ambient shading on nearby surfaces.
In callouts saved as detail views, an upright slab side wholly behind the section plane receives ambient
shading from blocker faces with nonzero area in the view projection. Native controls on Typical Floor Wall Connection
show a neutral exterior deck side when nearby walls are hidden. Its tone is independent of the graphics material colour.
The same projection rule applies to aligned opaque railing, baluster and curtain mullion faces
when the entire element lies behind the cut. An unlayered wall end behind the cut also uses the neutral
base in Fine sections and their callouts. In a regular Fine section or a saved detail callout, it receives
local ambient shading only from faces that are visible from the section plane. Overlapping mullions can hide the nearby caster even though its face intercepts
rays from the wall. Regular Fine sections apply this neutral base to mullions whose saved longitudinal axis is vertical and
whose geometry lies behind the cut. Only blockers that have projected area and are visible from the
section plane contribute a local shadow. In Stair Section, the near upright keeps its native neutral tone
even when its metal graphics colour is darkened.
In the architectural sample, the end of the cast-iron
balcony railing is nearly neutral in the native detail even when its material graphics colour is
darkened. The projected mullions in Typical Floor Wall Connection likewise retain their light
tone when their metal graphics material is changed. Nearby faces with area in the view projection
still contribute to their ambient shading.
In fine section callouts with ambient shadows, a view-aligned wall face uses its saved graphics colour
when its opaque material matches an explicit finish layer of the wall type and render appearance is disabled.
Core materials and category defaults use the usual wall base.
In a fine section callout, the saved parent view identifies the detail. Its panes composite the
material tint over the opaque view base, with surface marks and model edges drawn above them. Model
glazing marks take their width from the saved Fill Patterns projection pen at the viewport scale.
In a cropped fine detail, an unoverridden curtain pane receives terrain shading where the terrain
projects into its bounds. The shade is applied to the pane's opaque Hidden Line tone underneath the
glazing marks. In the lower pane of Typ. Wall Section, Revit's 600 dpi export lightens by 12.03 gray
levels when both topographies are hidden. The separate controls lighten it by 3.91 and 7.34 levels.
Hiding the pane or overriding it to 100% transparency exposes the darker retaining wall behind it.
The same two surfaces now darken the RvtIO pane by 13.20 levels. The 144 dpi mean absolute
gray error against the supplied PDF falls from 9.23 to 3.79 in the lower pane's measured interior.
In opaque overview sections, the nearer opaque frame of a window hides the projected sash edges it
covers. The frame's decoded openings leave the sash edges inside them visible.
In overview elevations and sections with a saved view plane, a nearer transverse face of the host
wall hides the spans of a projected window edge it covers. The same rule applies to windows in
fine opaque details and to projected doors in opaque overview sections. The wall's broad faces
allow the insert to show through its opening.
Opaque fine section callouts with ambient shadows also account for entirely glazed curtain panels
in a screen-space depth pass clipped to the saved crop. The pass adds the contribution of visible
panes to view-aligned walls with the default surface fill. The sampling extent follows the paper
scale and the added tone uses the remaining ambient light after the model-space shadow pass.
In the sample project's Hidden Line Main Stair Detail, the reference panel 977507 also changes the tone of
the retaining wall outside its projected outline. In the tested view, this tone is independent of the panel
material's graphics colour and transparency. The screen-space pass is an approximation of this effect.
In the sampled strip immediately to the right of the pane, Revit's median goes from 222 to 246 when the
pane is hidden. The isolated retaining wall reads 253. In RvtIO the same pane toggle moves the median
from 232 to 253. Hiding the terrain or the mullions together with the pane leaves the sampled Revit
median at 246, while hiding the floors lifts some lower samples by three to five levels. Using exact
per-pixel caster depths in the screen pass produces the same tone in the measured strip. Increasing
the retaining wall's local sample grid from 3 to 7 or 9 increases its error. Tracing floor shadows all
the way to the section plane also makes the wall too dark. At 144 dpi the sampled wall region's
mean absolute error rises from 5.67 to 7.11.
The pane's own gradient also survived material colour and transparency changes in native Hidden Line exports.
The isolated curtain host prints nearly white. Saved fine callouts collected as full sections shade aligned
curtain panels using the projected opaque scene and the neutral pane tone. The Revit 2022 controls hide
the basic wall instances and keep curtain host 847436 and pane 977507.
Across six samples around the Main Stair Detail pendant, the wall toggle decreases the native pane
median by 5–9 gray levels. In RvtIO the same toggle decreases the medians by 3–13 levels. The response
is stronger than Revit at the upper left and weaker to the right and below the pendant. Hiding the
topography and pad together preserves all six native medians. Using each projected caster's planar
depth in place of its mean depth also yields the same six medians in RvtIO.

For absolute tone measurements on this sheet, sample the paper in both exports. At (50, 20) PDF
points, the reference JPEG's decoded paper is gray 254 in Pillow and Poppler and gray 253 in
PyMuPDF. The vector export's paper reads 255. Changes against a native export made with the same
settings avoid that offset. In the pane-hidden export, the same native paper tone is visible through
the opening above the retaining wall.

In Revit, ambient shadows operate on the rendered view's image buffers. [Autodesk Revit API Developer's Guide](https://help.autodesk.com/cloudhelp/2026/ENU/Revit-API/files/Revit_API_Developers_Guide/Basic_Interaction_with_Revit_Elements/Views/Revit_API_Revit_API_Developers_Guide_Basic_Interaction_with_Revit_Elements_Views_Displaying_Graphics_with_DirectContext3D_html.html)
In controlled exports of the same wall and rectangular solid, the wall receives less darkening at
1:30 and 1:40 than at 1:20. At a fixed view scale, PDF export settings from 72 to 600 dpi preserve
the dimensions of the embedded shadow tile and the sampled wall's median tones.
Regular fine sections also approximate ambient shadows on supported planar opaque surfaces. Nearby
placed geometry reduces the ambient light at sampled points. Regular cropped sections include placed terrain
and other verified planar facets. An opaque hit inside the local sampling radius blocks its ray completely.
In regular fine sections, view-aligned upright furniture faces use a neutral Hidden Line base.
Only blockers with projected area contribute to their ambient shading. In the Stair Section control,
hiding the adjacent walls, floors or railings left the bench tone unchanged.
Fine section callouts also sample ambient shadows on the saved mesh facets of opaque cylindrical furniture surfaces.
The closed furniture mesh supplies the small facets of rounded ends as well as the long side facets.
Facets of the same cylinder can share one shaded image clipped to their combined outlines. The printer
preserves separate fills when an intervening projected face overlaps the cylinder.
For the cylindrical television housing in Main Stair Detail, analytic radial normals and denser ray
sampling were evaluated against the native export. Both increased the mean absolute raster error on the
housing at 288 dpi. Interpolation between the existing facet samples also increased that error.
View-aligned interior wall faces in regular fine sections also sample placed terrain as far as the saved section
plane. A terrain hit within the opening blocks the sampled ray independently of its distance from the wall.
In Revit 2022 controls on the Stair Section, hiding the terrain lightened the wall by the landing by
about 17 gray levels. Hiding the nearby perpendicular partitions changed the sampled tone by less than one level.
Upright opaque door finishes in regular fine sections use their saved material color as the base.
Placed terrain can darken the finish through the section opening. The calculation uses the saved cut plane
as the distance limit for terrain and keeps the finish's existing treatment of nearby model geometry.
In regular fine sections and cropped opaque details, only blockers with a projected face contribute to ambient
shadows on view-aligned interior or exterior finish layers of an exterior wall with an explicitly unattached top.
On a view-aligned exterior finish of a wall with its top attached, the occlusion contribution decreases
with the ray's distance to the blocker.
When the wall's saved top-attachment steps identify a roof, its faces are excluded from ambient
shading on that exposed finish.
Ambient rays from stair surfaces enter closed convex stair solids through their verified outward-facing boundaries.
In cropped opaque details, the saved direct-light share on a projected riser decreases with its angle to the
view. The Typical Wall Section control with a solid surface override identifies the risers behind the cut
and confirms that they share the native stair's surface shading.
Where the section plane intersects a stair, ambient shadow samples on its upright risers use blockers
with a projected face, including for risers oblique to the view. A native export with the stair hidden
confirmed that the light surface below the lower treads in the sample's Main Stair Detail belongs to
an oblique riser. Edge-on stair and slab faces otherwise over-darken the riser
in the model-space approximation.
For these receivers, a back face of a verified closed convex stair solid contributes only when
the section plane has a clear view of the sampled hit. In the A105 Main Stair Detail, a native
projection colour override identifies the exposed lower riser. The rear faces of the turn above it
are screened by nearer model faces. This lowers the mean absolute gray error in the riser crop
from 11.20 to 5.04 at 288 dpi.
The saved ambient and direct light
levels determine how much of the surface illumination can be blocked this way. Samples behind
nearer faces contribute to interpolation on the visible part of the same surface. When the regular sample
grid misses a thin face entirely, its nearest boundaries supply the sample positions. The tone is clipped
to the surface and its openings, with hatches and edges printed above it. In opaque cropped details,
slab sides use visible samples at cut caps. The nearest visible sample supplies the texture tone behind the cap.
Cropped section details with
saved ambient shadows composite supported view-aligned glazed panels and transparent mass surfaces over
their projected backing. The surface facing the view applies the material transmission once, with its
model pattern and edges printed above it. On opaque walls in cropped details, the direct component
decreases with the angle of incidence. The ambient tone visible through nearer glazing follows the pane
boundary and its inner loops. In the Revit 2022 Typical Floor Wall Connection control, a blank
region behind the lower curtain panel is 244 gray with the panel present and 253 with it hidden.
Changing the glass graphics colour to black or white, or its transparency from 90 to 70, 80 or 100,
does not change that region in the native export. Hiding the exterior deck raises the tone to 251,
while hiding the interior slab preserves 244 in that region. Moving the exterior deck along the view
direction changes the shadow even though its projection stays in place. The saved detail uses the
projected deck and railing faces behind the cut to shade aligned curtain panels over a neutral fill.
The shadow can sample those faces outside the viewport crop and is clipped to the panel. Glazing
patterns and outlines print above it.
An explicit transparency override on the pane does change its Hidden Line fill. With a gray
surface behind the pane, Revit covers it at 21% and blends it at 22%. At 100% the pane leaves the
backing visible. RvtIO reads the section view's element and category transparency overrides and
uses the element value when both are present. The override replaces the material tint with the
neutral Hidden Line pane fill and applies the saved transparency to the backing.
In opaque cropped details, planar walls, slabs and stairs occlude projected edges at
the depth of the overlap. Saved hidden categories contribute neither projected geometry nor cut outlines.
Coincident stair edges keep their individual depths until visibility is resolved.
Dashed drafting patterns on verified round shafts follow the cylinder's arc. The view origin
sets the pattern phase after radial projection onto the cylinder. The orthographic view compresses
both the strokes and their rounded pen footprint toward the silhouette.
The dashes keep the pattern's saved colour. A cropped detail section that shows surface patterns
treats a round structural foundation (a pile) the same way when it lies behind the cut plane and inside the far
clip: a vertical cylinder between two circular caps with one material. The reference draws the
material's surface pattern around such a pile.

Placed site objects print clipped silhouettes behind the model. Cropped opaque overview sections with surface
patterns, ambient shadows and a supported still solar setting shade crossed planting panels using the saved
date, location, project orientation and ambient and sunlight intensities. The diffuse tone uses either side of
each panel. Projected depth determines which parts of the panels receive the tone where they overlap. The
planting outlines print above the fills. Nearer terrain clips the visible fills, shade and outlines,
including the boundaries of planting faces viewed edge-on.

At 1:100 the diffuse panel tone is further reduced where nearby projected terrain fills a substantial
part of the circular screen-space sample around the panel. The filter uses the placed terrain geometry,
including terrain outside the paper crop, and respects openings in the terrain. A local average softens
the transition into terrain shade before the image is clipped to the depth-resolved panel fills.
The printer blends the tone across the internal joint of two visible panels owned by the same tree.
The blend uses the depth-resolved panel footprints and samples the existing terrain tone before painting
the transition. The original outlines remain vector strokes. In the Building Section control, both Revit
export resolutions show this transition at the same panel joint. Hiding terrain lightens the sampled
crown interior by about 9–13 gray levels, while hiding nearby trees lightens the left panel by up to
five levels. Turning sunlight intensity to zero preserves the sampled interior tones.
The terrain correction reaches its measured strength at the median coverage of the native
Longitudinal Section control, where visible terrain lowers the isolated foliage by about 35 gray levels.
As the projected terrain approaches this coverage, the diffuse shadow extends gradually into the upper
canopy. Sparse terrain retains the original panel tone.

Native Revit 2022 exports of the architectural sample show that crossed RPC foliage also responds
to projected scale and nearby geometry. At 1:100 the median tone of the isolated Longitudinal Section
crown sample is 242 on an 8-bit gray scale. It is 216 at 1:50 and 251 at 1:200 after aligning the
outlines. At 1:100, raising PDF export quality from 300 to 600 dpi changes those pixels by 0.09 gray
levels on average. Changing the saved solar time leaves the foliage tones unchanged. Raising the tree
8 ft at 1:100 lightens the crown by a median of seven gray levels when terrain is visible. With terrain
hidden, the aligned crown differs by 0.08 gray levels on average.
A projected terrain coverage probe calibrated on Longitudinal Section predicts the terrain's tone
shift in Building Section with a mean absolute error of three gray levels on the sampled interior
pixels. A distance-weighted world-space ray probe calibrated on the same section gives an error of
22 at the saved height. The coverage result measures an isolated tree with terrain. Neighboring
plants and model geometry also contribute to the native tone in a complete scene.

Revit 2022 controls in Longitudinal Section separate those contributions. Removing the building
lightens the saved oak and poplar crown samples by 9.7 and 6.3 gray levels on average. Removing
all other trees while retaining building and terrain lightens the corresponding crowns by 3.6
and 3.1 levels. Removing only the poplar lightens the oak by 1.4 levels. Changing sunlight
intensity from 0 to 100 preserves the sampled pixels on both crowns, with each tree isolated
and in the complete model. Setting cast-shadow intensity to zero also preserves the crown pixels
in the complete model.
The current RvtIO print renders the measured oak interior 7.6 gray levels lighter than the native
export and the poplar 7.8 darker. With the same visibility changes, removing the poplar and
removing all neighbors raise the printed oak by 0.29 and 0.52 levels, respectively.
Counting only terrain closer to the receiver in the existing
coverage curve increased the estimated error on both trees. Fitting the full native tone from
projected coverage and depth improved the held-out oak and Building Section tree in the respective
best trials, while increasing error on the held-out poplar. These controls give separate targets
for the ambient base and the contributions of terrain, structure, and neighboring trees.


The isolated oak rotation control uses four rotations at 1:100 in both Longitudinal and Building
Section, each exported with and without terrain. When an apparent panel normal is reproduced by
the other panel with the opposite saved normal, the isolated tone can change from 242 to 253.
For example, this occurs between the saved orientation and the 90-degree rotation in Longitudinal
Section. An isolated-tone fit with a signed depth component transfers between the two views with
mean absolute errors of 1.77 and 0.48 gray levels. Terrain shade also varies with the signed panel
orientation. A projected-coverage trial matched the isolated terrain response within 5.38 and 3.37
levels when holding out each view. Adding separate structure and tree visibility terms to predict the
complete scene raised the error from 6.39 to 11.24 in Longitudinal Section and from 3.60 to 9.03 in
Building Section on the sampled foliage. The isolated controls constrain the panel response. The
interactions between terrain, structure and planting still need a complete-scene model.

Discovered light-source construction faces are omitted from elevations and sections.
Fine Hidden Line sections and full-section callouts shade view-aligned, opaque lighting fixture faces over
the neutral base of an isolated fixture. They sample nearby geometry and the terrain in front of the fixture
up to the section plane. Regular sections also sample more distant model surfaces through the section opening.
In the native Stair Section, changing the pendant's graphics material color preserves its tone. Hiding the
terrain or surrounding model geometry lightens the fixture.
Fine sections retain small planar faces of placed lighting fixtures, including the facets of thin
suspensions. Coincident projections remain separate by depth until visibility is resolved.
Opaque building sections saved with the Fine detail level retain these faces at overview scales as well.
Fully nearer solid faces without openings clip the covered spans of constant-depth fixture edges.
In opaque building sections, placed fixtures with complete closed planar and cylindrical solids
also draw their visible projected silhouette. Closed shades with planar caps, cylindrical rims and straight
revolved sides contribute their own part of the silhouette. The projected union accounts for the rest of the
fixture. Joints between facets on the same side of a smooth rim are hidden before projection can discard one
of those facets. Saved interior and mounting edges remain visible where the section allows them.
In opaque overview sections saved at Fine detail, complete closed plumbing meshes can contribute a projected
outline when the regular face projection leaves the fixture without ink. This recovers small fittings such as
the kitchen tap on A103 while allowing the usual edges to carry the interior detail of larger fixtures.
The projected facets of an opaque fixture recovered this way clip spans of projection edges that lie
entirely behind the fixture in the model.
Elevations and sections print supported window and door opening symbols from the placed family's saved
lines. Paired direction filters select the visible side. A saved detail-level condition applies where present.
The graphics style supplies the width, colour and paper dash lengths. The symbol lines go through visibility
before they are added to the model edges.
When a saved elevation shows surface patterns, front-facing walls print supported drafting grids in paper
units from the view origin. Continuous grids leave decoded wall openings clear. Dashed grids print on
faces without openings.
Opaque hidden-line elevations with supported view-relative lighting project cast shadows from walls, roofs,
floors and stairs, and from the planar faces and mesh facets of placed railings and the mesh facets of planting.
Front-facing surfaces parallel to the view receive these shadows. Opaque skylight frames cast shadows onto
the sloped face of their saved host roof when that face
has decoded openings.
Placed structural columns cast shadows from their planar faces when the face material does not declare transparency.
In patterned overview elevations, the planar faces of placed curtain wall mullions and doors
with saved curtain-grid membership cast shadows when their material is opaque. The category
projection pen suppresses offsets it already covers at a shallow recess. On the South elevation
of the architectural sample, the close door and a farther wall cast overlapping shadows. In Revit,
hiding the door exposes the much wider shadow from the wall. Hiding both exposes the farther glazing.
The saved intensity controls the fill. Face openings and the visible terrain cut clip it, and model edges
and surface patterns print over it.
In patterned overview elevations without active cast shadows, verified round structural column shafts use the
placed symbol's analytic cylinder and the saved drafting surface pattern. Nearer opaque faces clip those
outlines, and their openings leave the exposed portions visible.
Patterned overview elevations draw the outline of a placed vertical cylinder, such as a flue, when its
paired native cylindrical faces match the placed facets and both rims span the projected tangents.
Wholly nearer opaque faces clip the covered lengths of the flue outline. Their decoded openings leave the
exposed edges visible. The saved light direction sets the edge of the cylinder's own shadow. Cast shadows
use the plane through the two projected tangents.
The saved view plane also clips the casters for shadows on model surfaces and plants.
An elevation projects the complete RPC planting proxy when its saved element outline reaches the view plane.
Branches on the viewer's side can remain visible with the insertion point on either side.
The same lighting projects building and placed site mesh shadows onto sloping topography. In elevations, model
casters are clipped at the saved view plane before casting onto terrain. The site's offscreen RPC casting rules
also apply to sloping terrain. Closer terrain facets
mask shadows on the terrain behind them. In cropped elevations, placed terrain also clips planar building faces,
their patterns and cast shadows, and the portions of projected edges known to lie behind the terrain.
In cropped opaque overview sections with surface patterns, the same depth clipping applies to wall faces.
Projected terrain covers the parts of retaining walls behind it, including their surface hatches.
The native Longitudinal Section exposes the continuation of the concrete hatch when the topography is hidden.
Overlapping opaque wall faces are clipped at their plane depths across the overlap when either face is
oblique. Openings in the nearer face leave the farther surface visible. This keeps the shaded face of
the slanted retaining wall visible in Building Section where its back face has a nearer mean depth.
With ambient shadows enabled, these sections also sample the placed terrain between a patterned wall
and the section plane. The saved ambient intensity and distance along each ray control the terrain
contribution. Native controls on the Longitudinal and Building Sections show that hiding the terrain
lightens the exposed concrete. Changing the concrete graphics colour, sunlight or cast-shadow
intensity leaves that tone unchanged in the Longitudinal Section.
Face-on patterned walls in these overview sections also receive a screen-space contribution from
other opaque walls. The printer compares the projected model depth with and without those walls,
retaining the terrain contribution underneath. Hiding the other walls lightens the exposed concrete
in the native Longitudinal Section and leaves the corresponding concrete in the Building Section
at the same sampled tones.
A projected vertical face in the single structural layer of an exterior wall uses the neutral
Hidden Line tone when the face has no surface pattern and its material is opaque. The same terrain
sampling shades that face to the section plane. In a Revit 2022 control, the isolated concrete retaining
wall in Building Section is neutral gray 253. Restoring the terrain darkens its visible surface.
Visible neighboring walls contribute further shading to oblique unpatterned exterior cores. The
screen-space pass samples the local depth of each planar face and keeps the terrain tone as its
base. In Building Section, hiding the above-grade walls lightens the visible retaining face by a
median of three gray levels. Hiding the foundation walls preserves the same sampled median.
In supported medium and fine sections, the material of a single-layer wall fills its closed cut profile
with the saved drafting pattern and cut-pattern color.
Overview elevations with surface patterns also clip projected model edges where a visible planting facet lies
in front of the entire edge depth. Datum and annotation strokes retain their own visibility.
A common vector fill joins the shadows across visible facets. In a cropped elevation the saved view plane also
receives shadows from planting facets in front of it that face into the view or are edge-on. RPC plants
whose saved element outline lies entirely in front of the plane are excluded from this cut shadow.
In opaque overview sections, projected wall paint is clipped against visible patterned roof faces
using local face depths. This preserves the roof pattern where the roof passes in front of a wall.

The ground cut retains the eligible shadows under its hatch and clips them to the soil profile and the
closed cut contours.
Opaque site plans with supported lighting project shadows from planar roof, wall, floor, stair, terrain and pad faces.
Site plans use placed model geometry for these surfaces and shadows. For elements in a family definition,
their visible placement comes from the family occurrence.
Floor and stair tops up to four feet below the plan's bottom plane contribute their visible projected
outlines in opaque site plans. These outlines leave the ground and its shadow visible behind them.
Walls outside the level used for the site footprint can contribute visible planar top faces above the
bottom plane and below the cut. The top outlines follow the saved geometry, omit seams between joined
coplanar faces, and skip coincident spans drawn by other site surfaces.
View-relative lighting uses the view's right, up and depth axes for the saved azimuth and altitude.
At a fixed azimuth, the altitude changes the shadow displacement along the view's up axis only.
A zero altitude can still cast shadows along the view's right axis.
Opaque planar frame faces of visible hosted skylights in the saved view range also cast shadows.
Site equipment casts shadows from faces that pass the saved top-plan visibility filter.
Visible opaque railing facets below the site cut plane can cast shadows, including the saved facets of thin
rail wires. Facets excluded by the saved top-plan filter are skipped. Copies of owned top-rail faces defer
to the top rail's own visibility. Thin shadows remain vector fills, so their fine raster coverage can differ
from a Revit raster export.
The closest visible receiving surface above the authored ground plane receives the shadow, including sloping terrain.
Visible terrain faces that turn away from the saved light also use the view's shadow tone. Nearer
surfaces clip this shade in the same way as cast shadows.
Terrain edges also cast onto the ground plane outside the terrain mesh. The PDF joins the shadow facets in a single fill.
Roof shadows retain their receiving face and print above that face's fill and below its surface pattern.
Continuous roof model patterns in opaque site plans use the saved roof surface-pattern pen and material color.
Their strokes clip to the face and its openings, independently of the roof outline pen.
Adjoining planar faces of the same roof print a shared 3D edge once, after both face fills.
The A101 site DXF assigns the ridge to the normal roof outline pen. Changing the interior-edge
colour, hiding the surface pattern and turning off shadows preserve the ridge in the Revit PDF.
Supported dashed drafting grids in the ground hatch use reusable PDF tiling patterns. The saved dash lengths,
row spacing, shift and origin define the tile lattice. In elevations the opaque hatched cut hides projected
faces and model edges behind the grade and pad profile. In elevations and sections, the topography cut pen
adds ink on the soil side of a closed building pad cut. The pad keeps its own cut pen along the full contour.
In opaque Fine overview sections, the projection pen of a closed, projection-only plumbing fixture
takes over the shared span where its opaque underside meets a cut building pad at the section plane.
In an elevation, the terrain pen also follows the part of a cut wall shared with a step between adjacent
ground spans. The wall's cut pen remains visible above and below the step. On A105 East, hiding native
topography removes this additional ink and preserves the retaining wall's cut line.
In an opaque section, vertical terrain at a building pad uses the soil half of its cut pen along a
shared wall or pad cut. The printer tests this contact at the model section plane and keeps the
terrain's drawn position at its inset plane. The exposed parts of the terrain side use the full pen.
On A105 Stair Section, hiding the wall in Revit exposes the full terrain pen above the pad cut.
Nearer opaque faces clip the remaining spans of walls and foundations after the grade trims them. They also
clip upright edges that project into a building pad excavation.
Openings in the covering faces preserve the visible parts of those edges. In sections that show the cut terrain,
closed intersections of walls, floors, foundations and pads mask this ground layer at the cut plane. The layer covers
projected surfaces behind the ground, so a distant wall cannot hide the grade at the cut. Model projection
edges behind the cut are clipped to the visible side of the ground. In cropped overview sections that show
surface patterns, the exposed front-facing perimeter of the original terrain projects behind the cut. Nearer
surfaces and the cut ground occlude its visible spans, and the view's active far clip bounds them. Where no far
clip is enabled, the stored crop depth does not trim the perimeter. Supported dashed drafting grids on wall faces
use the same PDF tiles and retain the projected face outline.
In opaque hidden-line elevations with a saved gradient background, the PDF shades from the sky colour at
the model crop's top to the horizon colour at model elevation zero. Where the cropped elevation uses terrain
receivers for cast shadows, the saved ground colour fills the crop below the horizon. The saved view plane
clips the terrain surface in elevations that cut the ground. Projected terrain and model faces cover the background inside the
model crop. Small topography facets cover the saved sky gradient even in elevations with cast shadows turned off.
These elevations also draw the exposed front-facing perimeter of the original terrain with its projection pen.
Coincident copies of a triangle count as one incident face when identifying the perimeter. The view bounds,
nearer geometry and projected terrain or ground on the sky side clip the line.
In cropped opaque elevations, nearer placed terrain hides model edges and planar face fills even with cast
shadows turned off. The saved view plane and active far clip bound the terrain used for visibility.
In cropped opaque Fine elevations with surface patterns, rectangular floor cuts whose total thickness
matches the saved compound structure also draw the boundaries between layers at the hatch band heights.
Elevations at 1:100 and coarser clip projected model geometry and its openings at the saved
view plane. Touching windows hosted by the same element retain their shared coplanar jambs.
Where the saved frame faces contain glazing openings, the jamb ends at the nearer opaque sill.
An opaque frame also covers the recessed sash edges of its own window outside those openings.
In overview elevations with surface patterns, curtain glazing clips projected stairs, railings, lighting
fixtures and furniture where they pass behind the pane. Analytic round railing strokes use the same visibility test.
In hidden-line overview sections, the curtain panel and mullion can each ink their common projected
boundary. Preserve the panel edge along the mullion boundary when both components have the same saved
curtain host. The host's coarse surface leaves its child outlines visible. Interior spans still go
behind the mullion. On Technical School A2, hiding either category
in Revit leaves one 0.1 mm stroke, and hiding both leaves neither.
Elevations and building sections at 1:100 or coarser with a saved view plane draw placed planting and
entourage from their projected mesh facets.
In opaque building sections at these scales, nearer planar furniture faces clip the covered spans of
window and door opening marks and constant-depth window jambs. Opening marks retain the dash pattern
and phase of the full family line.
When the view shows surface patterns, the planting pen also draws the open boundaries of triangulated
planting meshes. An exposed boundary can print even when its face projects edge-on. Its two endpoints
supply depth for clipping behind closer model, planting and terrain faces, and the active far clip bounds
its projection. Shared triangle edges and edges created by the view cut stay hidden. The visible
ground cut still masks the projection below grade.
The view plane clips the mesh, the model crop clips its projection, and a joined fill retains the silhouette
through small facets without printing the internal triangle edges. An RPC planting whose saved element
outline reaches the view plane keeps its projected silhouette and visible edges when its entire display
mesh lies in front of that plane. Its retained display facets also receive shadows from the same plant's mesh.
With supported cast lighting, the triangulated site meshes also receive shadows. Ray projection uses the
facets behind the saved view plane, and the closer plant facets mask coverage on plants behind them.
In those elevations, opaque model faces and site objects clip planting fills and their shadows according to
the depth at each intersection. Model face openings leave the planting behind them visible.
Placed site families retain the exterior boundaries of small mesh facets, including rotor blades.
Closed site solids also print shared edges between distinct planar faces, including edges on inner
boundaries. The view depth and nearer facets clip these edges, and the silhouette supplies any
coincident strokes. In lit elevations the solid casts shadows from its tessellated geometry onto its
own visible planar faces with the saved shadow intensity.
Intact site solids also use placed circular trims of revolved surfaces and circular rims shared by
cylindrical and planar faces. The same depth checks clip occluded parts of these curves. The wind
turbines use these boundaries on the rotor hub and the recessed tail.
In cropped opaque Fine sections, an intact vertical site shaft with two saved cylindrical faces
uses the exact tangent outlines and silhouette after its placed caps confirm the radius and extent.
The view and intervening model faces retain their existing clipping. With ambient shadows enabled,
the projected fill samples the wall and other model geometry between the shaft and the section plane.
The gradient approximates the Hidden Line tone. When only the matching circular end rings are
available, they provide the curved surface for shading inside the saved silhouette.
In elevations, faces wholly behind a closed site solid leave its outline visible. Faces with
overlapping depth ranges can still mask it.
On the South elevation, the turbine masts continue in front of the farther retaining wall and
terminate at the nearer foundation. The native PDF and DXF agree on the four restored spans.
On the West elevation, the overlapping face keeps the turbine footing hidden.
In opaque overview sections, closed site solids can cover farther model faces. The visible overlap
prints with the Hidden Line fill, and closer cut and projected faces clip the fill and outline.
In the Longitudinal Section of the architectural sample, the turbine masts overlap the farther retaining wall
and end at the nearer wall. Hiding the nearer wall in Revit exposes the rest of the masts.
Materialless entourage display meshes made of two perpendicular upright planes print their joined
silhouette. The printer recognizes the saved triangles, including an optional flat base. With saved
cast lighting, their visible faces use the shadow tone where the light reaches the opposite side.
In cropped opaque Fine sections, placed entourage meshes project behind the view plane with a white
silhouette. The active far clip and nearer model faces bound their visible outlines.
Their fills and shadows are clipped behind closer geometry, including foreground planting. Other
materialless entourage meshes retain the edges of their visible triangles. At a section plane the
printer trims the original edges without adding a cut edge across a triangle. Site edges with the
same pen and projected endpoints are inked once after visibility and crop clipping. For a mesh
that lies fully behind the cut plane with only back-facing or edge-on triangles, the printer also
outlines the projected silhouette, without adding its triangulation diagonals.
In elevations, a materialless triangular entourage mesh with nonparallel faces and a visible front
face uses its nearer facets to hide farther wire edges when it lies within both view depth limits.
Meshes formed by parallel panels retain the panel outline treatment.
When a nearer model face clips the entourage outline, its saved openings leave the visible spans through the face.
In oblique elevations and opaque overview sections, the nearer portions of a crossed figure's upright
panels hide the farther ones. This exposes panel edges inside the silhouette. Sections apply this rule
to figures behind the cut plane.
For a crossed entourage figure seen edge-on, the printer projects the upright panel's outline
within those depth limits. The second panel masks any part of the outline behind it.
With saved cast lighting, materialless entourage triangles and their projected shadows are painted over
farther model faces. Nearer model and planting facets still clip their visible area.
In opaque overview sections with ambient shading, projected crossed entourage panels receive
terrain shading in front of the farther model faces. Nearer surfaces still clip the visible fill.
In opaque vertical overview sections, a crossed entourage figure that intersects the cutting plane
prints whole. The nearer upright panel masks the farther panel where they overlap, and the figure
occludes projected model lines behind it.
Placed grouped electrical equipment in an elevation retains the visible outlines of its sloping planar
faces. The edge visibility pass measures depth at the edge and reads the nested material transparency
and the frame openings, so glazed arrays can show the geometry behind the cover.
The elevation uses the equipment material's authored shading colour when the RVT selects it instead of
the appearance asset. Transparent covers keep their edges without an opaque face fill.
Sections draw the silhouettes of supported round railing tubes from their placed cylindrical faces.
Fine sections keep both silhouette edges of saved lighting-fixture cables through edge consolidation
when the projected diameter fits inside the projection pen.
Opaque fine sections retain small saved planar window faces viewed square-on. The hidden-line
pass clips their visible sash and sill edges where nearer model faces intervene.
Nested round balusters use the paired cylinder surfaces of their placed mesh nodes. At a joint in the
same plane, the projected silhouettes meet without gaps. A baluster nearer the viewer still masks
the part of a tube it covers. The railing occurrence projects its linked generated symbol once.
The tube profiles share the section cut, view crop and hidden-line pass used by the rest of the model.
Plain text notes owned by a section use their saved 3D origins and text axes. Their frame and text
stay at paper size while the leader points project at the view scale. Sheet viewports apply the
annotation crop to these notes and preserve spaces inside wrapped lines.
A note of regular Arial takes its first baseline from the system layout of the font at its saved size,
and a right-aligned line ends short of the note's anchor by the amount the system layout is wider than
the glyph advances, because Revit sets the line by the system width and draws the glyphs with their own
advances.
Section and elevation views print supported filled regions from the line loops stored inside their
sketches. Drafting patterns use paper spacing and start at the saved view origin. The region type
supplies its colors and whether it masks the model behind it. The viewport crop and detail break
lines clip the result.
Model-scale detail components in sections and elevations use the placed symbol's loops, masking
fills, drafting grids and supported outline pens. The instance supplies the model transform,
including for generated symbols whose geometry differs from the family type. The viewport and
break-line masks also clip these fills. A break line drawn from its dedicated profile is excluded
from symbol painting. The section's saved Display Model setting can suppress the model projection
while keeping the owned detailing and datums. Technical School A2 uses this setting in Detail At Parapet.
Repeating details use the saved first placement, translation and count of the graphics array.
The symbol's boundaries, masks and drafting hatches are drawn at each placement. Boundary strokes
use the model pens for the view scale, and drafting grids share the view's paper origin.
Cropped hidden-line details at Medium or Fine print the drafting pattern of closed single-material
cuts through one-layer slabs, slab edges, beams and structural foundations. The slab layer or the
swept faces identify the material. Curved patches that lie wholly in front of or behind the cut plane
(the rounded edges of a beam or slab) leave the cut closed, so they keep the hatch.
Slab hatches in engineering hidden-line sections use the same halftone as slab edges.
The slab-edge and beam cut profiles mask the terrain hatch where they intersect.
Fine opaque overview sections split layered floor cuts along saved openings before printing the
material interfaces and hatches. Curved patches outside the cut plane leave the planar profiles valid.
In patterned overview elevations, verified horizontal and inclined tubes no wider than the projection pen print once along
their placed analytic axis. The view plane, nearer model faces, planting and terrain determine visibility.
The tube strokes join the drawing after projected mesh edges are resolved. A tube's own matched curved
patches remain in the model shading and can cover other edges. Its axis stays visible wherever the rest
of the model and terrain leave it exposed.
If the first projected copy of a stair edge is hidden, a coincident nearer edge can supply the visible stroke
after it passes the model and terrain visibility checks.
Fine sections trim projected door and window outlines only along the portions covered by a wholly
nearer railing face. The remaining jamb segments stay visible between the rails.
Fine model sections keep the physical depths of door edges through that visibility pass. Identical
visible spans ink once after the viewport crop. With ambient shadows enabled, doors without
transparent panels use the authored grayscale shading colour on opaque faces that select it.
Nearer railing faces and separately stored balusters clip the covered spans of projected rail edges.
In opaque fine sections, nearer slab sides facing the view clip the spans of upright wall and railing
profiles that they cover.
Closed furniture meshes with saved cylindrical facets print their projected contour alongside their visible
model edges in fine section callouts.
The projection skips edge-on faces with openings because they cover zero area. An opaque overview section prints
the same contour for a placed furniture family instance that would otherwise ink no line, such as a chair whose
facets all project under the sliver area; furniture with lines of its own keeps them.
Regular opaque Fine sections also retain the visible portions of the outline along verified cylindrical faces.
The contour joins the ordinary model edges after applying the section's depth limits and nearer faces.
Shared model edges between same-facing facets of one cylinder are suppressed before projection filters
can discard either facet.
In opaque Fine sections, a nearer translucent plumbing fixture with known face depth masks only the spans
of projected furniture edges that it covers.
Placed furniture assemblies with closed mesh geometry also print their visible outer contours in
opaque overview sections when a cylindrical tube shares its two circular ends with revolved bends.
This restores thin frames such as bent chair tubing alongside their existing face edges.
For a closed furniture solid whose cylindrical blends share native edges with tangent planes, the
projected outline supplies the rounded corners. At a tangent junction, the shared native line
marks the exact seam in placed 3D coordinates. Subdivisions along that seam are omitted from the
planar face outline, and its other edges still supply sharp creases.
The Building Section follows the native profile of the rounded seats and retains the
horizontal edges above their bases.
Closed placed furniture with saved ruled faces keeps the small projected facets that form curved
profiles such as chair arms. Its projected edges use the depth of their original endpoints so intervening
faces hide only the stretches they cover. A warped facet occludes at the depth of each triangle in its
projected outline. Edges at distinct depths stay separate through occlusion. When neighboring facets of
one saved surface subdivide a shared edge differently, the common spans are suppressed while visible
outlines and boundaries between saved surfaces remain.
In fine opaque cropped details, coincident vertical railing and curtain-wall mullion edges retain their native depths through clipping.
A nearer solid can mask the middle of a post while its upper and lower spans remain visible.
Fine sections retain separately visible edges of the same thin rail profile when consolidating
coincident strokes.
When several railing faces share a projected edge, a fine section checks their actual endpoint depths.
An edge shared by coplanar faces on both sides at every depth is an internal seam, including when the
railing and its embedded components repeat those faces.
In coarse sections and elevations with a saved view plane, coincident rail projections keep their distinct
depths until the visibility pass. Coarse elevations apply the same rule to walls, windows and doors. Nearer planting facets clip
the surviving segments. In elevations with a saved view plane, horizontal and vertical boundaries of the same visible railing
face remain distinct when their separation on the sheet exceeds the projection pen width.
For a single prismatic top rail viewed square-on, the printer checks the original face boundaries for
visibility before removing duplicate projected outlines. It uses the depth of the rail face along
each edge so that nearer geometry, such as a mullion, can hide only the covered span. The view crop
trims the source edges without adding a cap where the rail crosses the crop boundary.

Fallback level lines are thin and dashed (3 mm on, 1.5 mm off on the reference). Each spans its decoded datum
envelope while the datum stays near the crop; where the datum runs far past a narrow crop (the stair at 1:50),
the line is clipped to the crop plus a label-strip margin on each side, as the reference ends its lines at the
markers just past the frame. Each line ends in the marker the reference export uses:
a circle with an arrow head at the right of the drawing, the level name above and its height in millimetres below
(Roof Line 6000, Level 2 3000, Ceiling 2700, Level 1 0, Level 1 Living Rm. -550, Foundation -800 on the sample).
A section shows a level only where the level's extent reaches the volume the section looks into: a level that ends
on the viewer's side of the section plane, or begins past the far clip, is left out.
A saved level line dashes in the pattern of its level line style, whichever view it is in. A level that the view saves
no extent for, in an elevation with a model crop (a section view that prints uncut is one) whose datum records decoded,
takes its model extent clipped to the crop with the model crop margin and ends in its own head there, so this marker
stays only where the view decoded no datum records or has no crop.
Only the level records of the project are drawn: the families each carry their own reference levels under the same
category, which no project view shows. Each height is printed once even though the project holds many level elements
at the same height, and the drawing reserves a label margin on the right. The grids dash coarsely ([36 9 9 9] pt,
resolved from the grid type's center-segment line pattern) with solid white-filled bubbles, as the reference does.

The plane of a view is decoded from the view's own block (class 0x3F8): the block stores a point of the plane, the view
scale, the vertical axis and the camera direction, so an elevation is projected on the exact axes of the view and a
section is **cut at its plane**: the geometry between the viewer and the plane is removed, the polygons crossing the plane
are clipped, and the faces behind it are filled grey. The stored point is file feet, like every model coordinate, and is
converted to millimetres before the cut. On the sample, the Longitudinal Section of A103 shows the rooms,
walls and the stair cut at the section line. A view whose plane is not decoded falls back to the direction taken from its
name (North, South, East, West, Section projected along the short axis of the building). The edges the cut itself
creates ink with their own category's cut pen (a railing cuts thinner than a wall, falling back to the
Walls cut pen where the category decodes none); every other projected edge of a section or an elevation inks thin with the
projection pen of its own category (the Walls projection pen where the category decodes none), as the reference draws cut boundaries
heavy and projection linework light. Grids are datum elements: they ink with the
annotation pen table (pen 1 is 0.1 mm at every scale on the reference), not the scale-dependent model table.

A detail section (1:10 to 1:50) is printed when its plane is decoded: the cut is drawn inside the view's
own file crop frame (the detail's true extent: a roof detail's crop sits at roof height), clipped to it at
generation time. The stored viewport offset locates the view origin, which can lie outside the page while
its crop is on the page. The mapped crop keeps its stored position whenever it intersects the sheet.
If the whole crop falls outside the sheet, the title provides the fallback anchor. Without a usable crop
the cut falls back to a window of about 3.0 x 2.2 metres around the point of the plane. A stair detail (1:20) takes
the file's own crop frame, the way the reference places it next to the stair section; it keeps its grid bubbles
and the level lines whose height falls in its crop (Level 1, Ceiling, Level 2: the three bands the reference draws
at the same heights; the bands run to the label margin past the crop, while the reference ends each at its own
marker). A view the file places off the page
(a stair section whose stored centre is x = 0) is moved into the free space of the sheet, a drawing larger than its
place is drawn at a scale that fits, and every drawing is kept inside the page. Two drawings the file places on top of each other are separated: the later
one moves to the free place of the top row. A view of the section class whose name carries no compass word (a "Main
Stair Detail") is printed as a section too. The plane of a view is looked for in
every chunk of the file, and the block layout (class 0x3F8) takes precedence over the older signature, so the details are
found as well as the building sections. A viewport whose view is not printed (a wall section at 1:20, a schedule) is
neither drawn nor titled, so a sheet shows only the views the printer can stand behind. A stair section with a usable
crop includes the surrounding building cut within the crop. The stair-only fallback for a small-scale stair section
applies when its crop is unavailable. The tread/riser boards are the mass the occlusion pass needs, otherwise the stair-body projection
edges stay inked where the reference hides them (483 faces and 35 stair edges with them, 440 and 121 without).
Measured on the Revit sample project: the South view prints
the two-storey facade with its balcony rail, columns and roof on sheet A103.

A drawing the layout reduces to fit its place prints at the scale it finally has: its view title, the sheet scale
row and the plan page title name that scale, not the nominal one.

A plan's room colour fills carry the floor material's surface pattern where the file stores one: the floor type's
first compound layer (the top layer) names the material, `Material.m_surfacePatternId` names the pattern element, and
the pattern's `FillGrid` records give each line family's angle, origin, shift/offset and dash list in feet. A drafting
pattern (target 0) keeps its paper lengths, so the dashes print at their stored size whatever the view scale; the
reference draws the sunken living room's carpet as a `Sand` hatch inside the room's green fill, and the printer clips
the dashes to the room polygon the same way.

A stair belongs to both plans of its flight: the base level draws it going up and the top level draws the flight
arriving there (`STAIRS_BASE_LEVEL_PARAM` / `STAIRS_TOP_LEVEL_PARAM`). In a hidden-line view whose cut plane
crosses a single run with decoded linear boundaries, the printer uses the saved tread fronts and side paths.
The cut line goes through the last tread at or below the view's cut elevation, using the stair type's saved
angle and symbol size. The part below the line masks the room fill in white. The part above it uses the
stairs' above-cut projection styles and leaves the room fill visible. A straight run with both side paths
fully inside the visible range below the cut uses the saved tread fronts and a white mask across the run.
For the outline of a run above its plan cut, the saved inclined side paths supply the length of each
edge before projection. The printer fits the saved dash pattern on that length and projects the
dashes and spaces into the plan. A sloped edge must match both endpoints of its saved plan outline.
For a sketched run arriving at the plan's level below its cut, a stair path owned by the view identifies
the descending projection. The saved nosings and both side paths draw the run through its opening,
including treads below the plan's ordinary bottom clip. The joined side paths mask the room colour.
Visible opaque floors within the plan range at or above the last physical tread clip both the
stair strokes and its white fill. The projected floor rim over the flight prints above those fills.
Decoded holes in the floor keep the stair visible through them.
The attached top rail projects through the same opening when it lies below the plan cut plane. Its saved
top faces mask the parts of each nosing they cover at that nosing's elevation.
For a straight run meeting one sketched landing on the upper plan, the landing joint and run outline
come from the saved stair plan and landing sketch. An arriving run whose top reaches the bottom clip
can keep its nosings below that clip. Revit 2022 prints the saved riser pattern over the solid nosings
and clips both at the attached top rails. The inclined top faces between the first and last nosings
supply the exposed longitudinal rail edges. The far landing edge can still need clipping against
nearer model elements.
Other views and run layouts use the horizontal faces of the treads and landings.
An owned top rail with a decoded projection follows the host stair's cut line. The printer fills its
projected faces below the cut and inks the exposed boundary with the rail's projection styles. The
inclined side and its collinear flat end use one dash pattern fitted at the slope of the saved face. For inclined
round rods crossing that cut, the printer projects the saved cylindrical sides above the cut and fits
the saved railing dash pattern along the 3D stroke before projecting it onto the plan.
On an upper floor plan, the view's own `StairsPathElement` places the automatic descending arrow for a
single straight flight below the cut. For a sketched flight crossing the lower clip, the saved centre
path runs from the last physical nosing to the first nosing at or above the view's cut offset measured
from the base level. The linked arrowhead type sets the open tip for both paths. A straight vertical
descending path can display its saved horizontal Arial label and text offset. The linked text type's
opaque background draws a white rectangle behind the label at its paper size.

A plan also draws the elements below its level that its view range shows. `PlanViewRange2` is a nested object of the
view's block (not an element record): five offsets in feet (cut plane, top clip, bottom clip, view depth and a
reserved value) and the five level ids they are measured from. The printer takes the band between the bottom and top
clips and inks the railing top rails whose geometry stands inside it, which is how the observation deck's rail — on
the roof below Level 2 — reaches the Level 2 plan as the double line along the deck edge. Each plane of the band is
measured from its own level, so a bottom clip stored against Level 1 on a Level 2 plan is read from Level 1.
Architectural plans ink the rail outline with the saved top-rail projection pen. In opaque plans, the horizontal
top faces between the bottom clip and cut plane give the rail its white background. Sheet grids and dimensions
still draw above it. A door or window cutout contributes an outline when it intersects the saved band. The same
band takes the structural framing on a sheet: a beam names no level, so a plan with no view range draws none (a level
stored on the beam is not used), and one with a range draws the outline of every beam that stands between its bottom
clip and its cut plane, on a grid of at least 5 mm that coarsens for a long diagonal member. Mirrored members of an
X brace both print (their outlines differ although their boxes do not). Those outlines also widen the extent of the
plan, and with it the grid lines the plan keeps, and a plan with beams but no wall or column prints. A view printed
on its own does not read its range, so it draws no beams. The beams of rst_basic add about 2 MB to its PDF (5.2 MB
for the 8 sheets, 3.1 MB before): each outline is one segment per 5 mm cell edge, not merged.

The record sits behind a class of the view's block that is not decoded, so it is found by its shape: five finite
doubles, then five level ids, of which three or more are equal. Some views store the ids as two pairs (the cut plane
and the top clip from one level, the bottom clip and the view depth from another, the reserved one -1); that shape
is taken only when the first finds nothing, and only with two real levels, because a flag block of the same view
holds `-1, -1, 16777216, 16777216, -1` ahead of it. The shape is not proof: the record is not decoded, and a record
of another shape is missed. Of the 2022 samples tried, only the two plan views "Level 1" and "Level 2" of rst_basic
use the pairs.

When a floor of the plan's level has no decoded sketch, a single saved horizontal top face between the bottom
clip and the cut plane supplies its projection. The floor projection pen inks its perimeter and the edges of its
openings. Multiple upward faces in the band require a separate outline calculation.

A sheet's wireframe plan projects the straight horizontal members of floor area reinforcement between its
bottom clip and cut plane. It uses the bar's model placement and diameter. Coarse detail draws a centre line,
while Medium and Fine detail draw both sides and the two ends. The reader walks the file's own schema through
the plan's link overrides to its `ViewDisplayMgr`, so an otherwise identical Hidden Line plan keeps the bars
inside the floor hidden.

The area reinforcement of a wall divided into parts prints in the same plans, also where the view hides the Parts
category: its horizontal bars between the bottom clip and cut plane, and at Medium and Fine detail the circular
section of each upright bar that the cut plane crosses.

Wireframe plans also project standalone shape-driven bars whose top lies between the bottom clip and cut plane.
The print follows the saved straight segments and bends in model coordinates. Coarse detail draws the centre
line. Medium and Fine use the bar diameter to draw the sides and end outlines. Standalone bars intersected by the
cut plane, curved bars from area systems, area reinforcement hosted on an undivided wall and per-view reinforcement
presentation modes still need separate handling.

Wireframe plans also project closed vertical foundations whose top falls between the bottom clip and cut plane.
A prismatic cap uses its saved planar perimeter, including decoded openings. A vertical round pile uses its
analytic cylinder when both saved caps agree with it. The outlines use the Structural Foundations projection pen.
When the view enables surface patterns, a supported planar cap also draws the saved drafting hatch and color
from its face material, or from its structural material when the face does not name one.

Wireframe sheet plans can show walls based on another level when their solid reaches the plan's bottom clip.
If the cut plane crosses a closed planar wall, its horizontal section uses the Walls cut pen. A wall below
the cut plane uses its saved horizontal top outline and the Walls projection pen. The cut of a single-material
wall also draws its saved drafting pattern and color. This path needs a single planar solid without openings.

## Composing a sheet

`rvtio print project.rvt sheets.pdf --sheet A102` composes a sheet at the size the title block spans.
Supported Revit metric title blocks of 840 × 594 mm and 1188 × 840 mm keep their authored
extents for layout. The PDF fits and centers their content on the media of the sheet size rounded down to the device
grid of the export quality of the Revit PDF being imitated: `--export-dpi` (`SheetComposeOptions.ExportDpi`), 600 by
default.
Other near-standard extents use the A4 to A0 paper sizes. The `--paper` option applies to plans and views.
The media of a 840 × 594 mm sheet is 19 842 × 14 031 units of 1/600 inch at 600 dpi and 19 842 × 14 030 at 300 dpi, and
that of a 1188 × 840 mm sheet is 28 062 × 19 842 at both: reference PDFs exported at each quality have exactly these
pages (checked at 600 and 300 dpi only). A fit on the wrong grid moves and rescales every line of the page by a
fraction of a pixel, so compare a print with the reference exported at the same quality.
Seven tested window strokes on A102 align within 0.0002 paper points after the fit at 600 dpi.
Every placed viewport draws its view at the saved offset. The reciprocal scale in the viewport record
supplies the scale when the view's own parameter is missing. The circled viewport number, view name,
scale and extension line use the saved label origin and length (`m_labelOrigin`, `m_labelLength`) and
the annotation pen. The sheet's supported horizontal notes use their saved note frame. The top of the
frame and the font ascent give the
first baseline. The stored frame height determines the spacing of multiple lines. Left-aligned sheet notes
in regular Arial use the font ascent and line height of the Arial layout at 384 dpi.
When a plan stores an empty datum extent map, its straight grids use the shared model endpoints and the
grid type's bubble visibility.
A rectangular model crop limits those endpoints with a fixed paper-space margin independent of the
annotation crop. For supported grids with saved per-view bubble settings and annotation cropping off,
the same margin limits the grid envelope.
When the model crop is disabled, supported straight grids use their saved model endpoints, bubble
visibility, leaders and dash pattern.

An uncropped plan with the model XY axes uses the saved view origin, viewport offset and scale to place its
geometry. Disabling the crop leaves this transform in place. This keeps a datum or model feature at the same sheet
coordinates when the geometry included in the print changes. Supported saved linear dimensions print
at their authored positions in both cropped and uncropped axis-aligned plans. The dimension uses the
saved segment text offsets and plain text below the value. Supported moved labels draw a curved
leader when enabled, and a straight witness line uses its saved gap where one was edited.
Continuous dimensions can print an explicitly formatted alternate unit below the line, including
fractional feet and inches. The upper row uses the project length format.
A supported style ends in a diagonal tick or in open arrows. A dimension with arrows is unsupported when one of
its segments is shorter than four arrow lengths on paper, where the reference moves the arrows outside.
A sheet plan without visible dimension elements omits the generated grid chain. The grid approximation remains available
when only unsupported dimensions are visible, and in standalone level plans.

Axis-aligned plans print spot coordinates whose leader bends once into a horizontal shoulder to the right of the bend.
The north and east values are the ones Revit saved with the element, in the project length format, each after the
indicator of its type, north above east. The symbol of the type stands at the end of the shoulder, turned so that its
long arm runs back under the text, with its lines and solid filled faces. The leader ends in the type's filled
arrowhead at the marked point. The two lines of text form one left-aligned block: its middle stands back from the end
of the shoulder by the type's horizontal offset and its bottom rises above the shoulder by the type's text gap.
Regular Arial uses the system font layout Revit uses. In the reference export the text sits about 0.09 mm higher than
this gap gives. Revit prints the circle of the symbol with ten chords, where the print uses the finer chords stored
for the symbol. A spot coordinate with a shoulder to the left, an elevation in its text, another order of the values,
indicators after the values, text below the shoulder or turned with the leader is not printed.

Measured on the Revit sample project (rac_basic_sample_project.rvt, six sheets A001 and A101 to A105): all six pages are
841 x 594 mm (A1, the size of the "A1 metric" title block), and sheet A102 draws "Level 1" at (180, 453) mm and
"Level 2" at (530, 453) mm at 1:100, the positions the reference PDF export shows. The linework of the title block family is decoded from the symbol (its GLine objects, in symbol feet at the sheet position, each in its graphics style's annotation pen); the fixed texts (TextNoteData + RtfData) and labels (TagNoteData, resolved from the sheet and project parameters) are drawn at their anchors; where the linework decoded the composer draws it instead of the page border and the title block strip
on the right of the page (built from the sheet's own parameters and the project information (the organization, the
project name and its number come from the project information element when the project information stream does not carry
them), plus: a logo area, the project area, a revision table
(No. / Description / Date) and the sheet information (name, number, issue date, drawn by, checked by)).

Views that reach onto one another do not erase each other's lines, as in the reference export. An elevation, section
or 3D view that hides its own projected lines with white and overlaps a view placed before it is written as a
transparency group that darkens the page, so that this white stays inside the group. What the reference paints still
covers the earlier view: the cut regions, solid filled regions, and the other white fills of the view, such as masking
regions and text backgrounds, are painted onto the page under the group. Lines of the earlier view that the reference draws over a cut
region of a later one, as it did with a grid line of a plan, are covered. Plan views erase as before. Sheets whose
views are apart contain no transparency from this.

Title-block notes use their RTF font size and stored alignment. Labels use the linked font's cap height, their
stored alignment and rotation, and the saved text width when wrapping is enabled. The scale field uses the
sheet's override when present or reports the printed scale. Sheets with multiple scales show "As indicated". 3D views
do not take part in it: the scale is that of the sheet's other drawn views. A schedule has no scale, so a sheet
that holds only schedules leaves the field empty. The same holds for the scale line of a viewport title: every view
but a 3D one is captioned with its scale, whatever it is named, and a 3D view carries none.

## Printing a sheet

```sh
rvtio print project.rvt sheets.pdf --sheet 516334
rvtio print project.rvt sheets.pdf --sheet 245623,516334   # one page each
rvtio print project.rvt sheets.pdf --sheet A102 --where "Drawn By=AB"
rvtio print project.rvt sheets.pdf --all-sheets --where "Appears In Sheet List=Yes"
rvtio print project.rvt --list-sheets
rvtio print project.rvt --list-sheets --where "Sheet Group=Architectural"
```

`--where NAME=VALUE` (also `NAME!=VALUE` and `NAME~TEXT` for contains, `*` and `?` wildcards, repeatable,
case-insensitive) keeps only the sheets whose parameters match, as in `rvtio sheets --where` (see
[sheets and viewports](sheets.md)); with `--sheet` a sheet prints when it is one of those numbered and matches
the filters. A misspelt name or an empty match exits with code 1.

A sheet is printed from the linework the reader decodes: the location curves of the elements the sheet owns (the page
border, the title block frame and its rules, the tables drawn as lines), at their sheet coordinates. The page is the size
those curves span, snapped to A4, A3, A2, A1 or A0 when it is within 8 mm of one (a sheet whose curves span
210 x 297 mm prints on A4); otherwise the page is the extent plus a margin. The sheet number and name are written in the
upper-left corner with the embedded font.

`--list-sheets` prints the id, number, name, extent, curve count and text count of every sheet with a page-sized
linework (a frame smaller than 50 mm is the drawing frame of an embedded family document, not a sheet).

The text of the sheet is printed too: the reader decodes the RTF string of every text note (class 0x0F83 block) into
plain text, with the position the block stores in feet and the font size the RTF declares, and the page writes each note
at that position with the embedded font. A title block therefore prints with its labels ("Изм.", "Кол.уч.", "Лист",
"Согласовано" and so on) and the sheet number and name are written in the upper-left corner. The text alignment inside
its box and any rotation are not decoded, so a note is drawn from its stored position as a left-aligned baseline.

A placed view is not composed into the page yet (its viewport has no decoded position), so the drawing area of a sheet
stays empty.

## Phases and design options

A view shows what its phase, its phase filter and its design options show. This holds for plans, elevations, sections,
the site plan with its building, and the isometric stand-in for a 3D view, on a sheet and printed on its own
(`--view`, `--all-views`, `PlanPrinter.RenderView`). A room tag, an opening mark, a property segment tag and a planting
tag go with the element they tag.

- **Phase.** An element is existing, new, demolished or temporary in the view's phase, and the view's phase filter says
  whether that status is displayed. No filter shows an element that is not built yet or was demolished in an earlier
  phase. A view without a stored phase is not filtered by phase, and one without a filter, or with the filter "None",
  only leaves out the rooms of other phases. Elements without a phase, such as annotation and datums, stay.
- **Rooms and spaces** are drawn only in their own phase.
- **Stairs and railings.** A part that stores no phase takes the phase of the stair or railing that owns it.
- **Design options.** An element of a design option is drawn when the view shows that option: the one the view picks for
  the set, else the primary option.
- **Filters.** An element that a filter of the view selects is left out when the view switches the filter on and does
  not show what it selects. A filter selects an element when its category is one of the filter's and its text rules hold
  (begins with, contains, ends with, equals, the inverse of a rule, and "and" / "or" of rules), compared without regard to
  case, for example on the system classification of a pipe. A rule of another kind, a parameter the element does not
  carry and a parameter of the element's type decide nothing: the element stays.
- **Without a view** (`--level`), the print draws what exists in the last phase of the project, in the primary options.
  Rooms are not filtered by phase there, and no filter applies.
- A view whose phase or options leave nothing to project prints a page with its name, so the other views of a set still
  print.

A view printed on its own takes only its phase, design options and filters this way. It still does not read its view
range, its crop, or its hidden elements and categories.

Limits:

- The "Overridden" presentation of a phase filter prints as "By Category": phase graphic overrides are not applied.
- The graphic overrides of a view filter (colour, line weight, pattern) are not applied; only the filters that hide are
  read. A rule that compares a number, an element id or a whole number is not read; an element is left out only when
  the rules that are read settle it.
- A model whose phase order is not decoded is not filtered by phase; the design options still apply.
- In files saved by Revit 2024 or later, the design option a view picks is not read, so the view shows the primary one.
- A legacy stair whose phase is not decoded is not filtered.
- In elevations, the opening that a left-out door or window cut stays in the wall. Plans close it.

## What is drawn

| Content | Source |
|---|---|
| Walls | the stored location line, drawn as two sides its stored width apart, the stretch between them poche (filled grey) with end caps (`WALL_ATTR_WIDTH_PARAM` of the wall or its type; 100 mm when neither stores one); a stopping end joined to another wall (butt join) is cut back flat at the partner's near face instead of running through it, as in rvt-rs #1474 and RE-488 (orthogonal joins only; mutual end-to-end L corners, mitre joins, roof-joined walls and ambiguous ends keep the stored line) |
| Openings | the cut loop of a hosted door or window, transformed to the model, leaves its stretch of wall out; the wall is drawn in the pieces between its openings, with a jamb at every cut, and a window gets a light line across the opening |
| Columns | the stored bounding box footprint, as a filled rectangle |
| Grids | the stored location lines, clipped to the extent of the level (a grid line can run far beyond the building), drawn dashed with the file's center-segment pattern like elevation grids, with a white bubble and the grid name at both ends |
| Floors | the sketch loops of the floors of the level, light under the walls |
| Rooms | the largest horizontal face of the room's decoded boundary, including the boundary cache for curved walls, filled with the room colour and tagged with number and area. The printer derives area from that face when the room has no area parameter |
| Doors | the leaf at one jamb, perpendicular to the wall on the side the door opens into, and the quarter arc it sweeps |
| Furniture | the horizontal faces of the furniture, casework, plumbing fixtures, specialty equipment, stairs and railings of the level, seen from above as light outlines (a stair names its base level, STAIRS_BASE_LEVEL_PARAM, not a level) |
| Door and window marks | a door's Mark in a circle beside the opening, a window's type mark in a hexagon, each on a leader line from the opening |
| Dimensions | a chain between neighbouring grid lines on all four sides of the building, with the distance in millimetres, as the reference plan dimensions it |
| Room legend | the stored room legend instance anchors the first swatch, and its type sets the swatch dimensions. The printer sets text spacing relative to that size and follows view visibility. An incomplete element table can use fallback swatches below the plan |

An explicitly unassigned room color scheme leaves the rooms unfilled. For supported solid room-name schemes,
the plan fills rooms that have a matching entry. At a supported door in a straight wall, the color extends
from the room's finish face to the center of the opening at the saved cut plane. This uses the door's
cached cut loop or the unambiguous gap along the wall axis in the section of its saved host. The wall
cut masks the solid parts of pocket door recesses. Hiding a door leaves the color
in the opening. The extension is applied to the color outline at print time.

Medium and Fine architectural plans print drafting cut patterns for single-layer walls using the
material's saved pattern and color, clipped to the wall's section at the plan cut plane. This includes
the concrete foundation wall on the A102 Level 1 plan. The view can hide wall cut patterns.

Architectural hidden-line plans draw the part of a closed wall's single sloping top below the
cut plane using the projection pen. Its section keeps the cut pen, including the shared line
where the slope meets that plane. Walls stored inside a family definition are omitted as
standalone elements. Both rules apply at the west foundation wall on the A102 Level 1 plan.

Architectural hidden-line floor plans also project a wall whose base is associated with another level
when its saved planar top lies below the cut and inside the view range. A nearer opaque floor hides
the parts under its face, retaining spans through floor openings. Cut walls take precedence over
the projected edges. The A102 Level 1 DXF assigns the two edges beside the stair to this wall's
projection, with the model's wall projection pen. A coplanar opaque floor keeps its own fill within
the overlap, and the exposed wall top uses white. The floor boundary within the wall top prints
with the floor projection pen. In A102 the saved floor edge bisects the top at the boundary of the
white strip in the Revit PDF.

When an architectural hidden-line floor plan hides topography, the printer projects the saved planar
pad top within the view range. Nearer floor faces, cut wall profiles and wall tops below the cut trim
the perimeter. A sloped wall top can extend beyond the end of its cut profile. A pad edge coinciding
with a nearer model edge is covered. In A102 Level 1, the isolated pad has eight perimeter edges.
With the saved walls and floors visible, the Revit DXF has four exposed spans. The model clipping
reproduces those same spans, including the two short corners beside the projected floor.

Architectural hidden-line plans project the shared boundary between separate floor tops at the
same height within the saved view range, including floors assigned to another level. Upper floor
faces, cut walls and curtain profiles mask covered spans. This preserves the two exposed segments
at the doors on the sunken floor in A102.

Architectural hidden-line plans print straight room separation curves from the view or its level.
They use the saved category projection style, respect the model crop and view visibility, and trim
spans covered by cut wall profiles, visible wall tops and curtain panels. The separation line between
room-colour fills on A102 is an authored model line, as confirmed by the Revit DXF with that line hidden.

Doors draw saved leaf lines and circular swing arcs using the computed family variant and its
instance placement. The plan's cut height selects the symbol's saved range. For direction-only
symbols, including doors in curtain walls, the cut must cross the placed door's vertical bounds.
Sliding door leaves can use a saved rectangular symbol. The visible frame is cut from closed solids in its
frame subcategory and printed using its cut pen. A family can limit curve groups to some view detail levels.
When no group shown at every level is a symbol by itself, the groups of the plan's detail level are joined, such
as a leaf line with its swing.
Wall openings come from the family's cut loop. The swing approximation covers cut-loop openings
without a matching symbol.
On a sheet, a plan leaves out the walls, columns, floors and rooms that its view hides, by element or by category, as
saved in the file; a wall the view hides has no wall gaps and no approximated door swing or mark for the doors it hosts
(the saved plan symbol of such a door is still drawn). A plan whose view hides every wall and column leaves its
viewport empty, because the plan takes its extent from them. A plan printed on its own does not read these hiding
settings (see [Phases and design options](#phases-and-design-options)).
A door or window that the view hides, by element or by category, prints no leaf, glass, frame outline, symbol or mark, but its
opening stays in the wall. The saved opening marks of hidden hosts are not printed. A PDF plan prints the opening marks
its view has saved and no others: a view without any gets none (the reference prints no door mark in the electrical
and structural views of the samples, which the generated marks used to add; E201 1.11 to 1.09, E301 1.20 to 1.19,
S205 1.01 to 0.98). Only a level printed without a view, and the SVG plan, still generate a mark beside each
opening. Hidden stairs and railings, by element or category,
draw no tread or top-rail outline, and a top rail is hidden with its railing.
Projected roof-opening outlines follow the plan's hidden-element list and saved vertical range.
The printer checks the height of the loop after applying the instance transform, so a skylight above
the range leaves the floor plan clear.

Plan PDFs draw visible `M_Break Line` detail components using the stretched outline and mask from
their computed family symbol. On sheets, the mask covers model graphics within the viewport crop.
Saved notes and dimensions are drawn over the mask.

Circular grid heads with a saved label use its text size, alignment and background in plans,
elevations and sections. An opaque label masks the area behind its text.

In opaque plans, furniture silhouettes and their fills respect saved view-direction exclusions
along the family's vertical axis when the placement keeps it vertical. If the filter leaves no
projected model face, the printer keeps the model silhouette until it can read the substitute symbol.

Plumbing fixtures represented by saved 2D family geometry draw the visible symbol lines in their
saved graphics styles, placed by the instance transform. Opaque views also draw decoded background
masks from closed face loops. Both follow the plan view range and hidden-element list. At medium
detail, supported plumbing families whose model body is excluded from the top view draw their
saved top-view regions, masking surfaces and symbolic lines, arcs and ellipses. A plumbing symbol
with no mask can combine saved linework with active model faces that remain visible from above,
as in a water tank with a symbolic body and a modeled cap. Furniture uses the same projection
when the family hides all model faces from above, including symbols with concave masks. If
furniture model faces remain visible, the saved mask must be convex and cover them.
In opaque medium-detail plans, a drawn horizontal furniture mask can cover the profiles of nearby
furniture. The mask uses its placed elevation, so the covered parts of a chair seat disappear under
the tabletop while the outline above it stays visible.

Generic model families whose body lies below the plan cut use the projected silhouette of their
model faces, with the same visibility rules as furniture. In architectural Hidden Line plans,
opaque horizontal casework faces from verified closed solids clip the parts of these outlines
that lie behind them. The cover retains the face's openings. In A102, hiding the countertop in
Revit exposes the dishwasher body. Printing only the exposed outline lowers the mean absolute RGB error in
that crop from 14.48 to 3.31 at 288 dpi.
When the saved plan cuts a closed generic-model solid, the printer joins unambiguous section endpoints
within the 0.1 mm section resolution. Nested contours show the cut around an opening and leave the
opening out of the cut fill. Faces with openings wholly above or below the visible range do not block
the section. A face with its own opening inside the range still needs a supported projection.
An opening at the cut also shows the exposed outline of an upward horizontal face underneath it.
Faces between that outline and the cut hide the spans they cover.
In an opaque plan, supported plumbing fixtures, generic families and casework made of closed solids
can also show individual solid silhouettes and the rims of top openings. Casework uses these profiles
when its saved faces are all eligible for the top view. Surfaces above a line hide the covered spans.
Architectural hidden-line plans also use these profiles for specialty equipment contained between the
saved bottom and top planes. Equipment that crosses the cutting plane retains the visible component
outlines, including the refrigerator and oven profiles in the Revit DXF for A102.
The boundary shared by an upward planar cap and a vertical face also prints inside the projection
of a closed equipment body. Surfaces of the same body and of neighboring components hide covered
spans. This preserves the oven's interior step in the A102 kitchen plan.
In opaque plans, generic-model solids retain a saved horizontal circular rim where a planar face
meets a cylinder. When an adjacent coaxial surface stays outside the circle, its projected facets
cannot hide the rim. This restores the recessed plate rims in the A102 kitchen.
Native surface tessellation supplies the outline when a folded polygon cannot be triangulated in its
local projection.
An edge-on planar face contributes no area to the top-view silhouette. Skipping that face preserves
the boundary shared by the furniture's upper and lower surfaces when placed vertices carry rounding noise.

A plan viewport whose view decoded an axis-aligned crop frame draws only that rectangle at generation time, the way elevations do (the scorer counts vectors, not the page clip): walls, furniture and opening frames outside it are dropped, their crossing edges cut without inking the crop boundary, like the reference cuts linework at the viewport frame. Grids keep running past the crop to their bubbles, as the reference draws them to the bubble row.

The page is white with a frame at the margin, and the drawing is centred. Lines print with the weights of the document's Object Styles at the view scale (walls and columns cut with the Walls cut pen, section faces with the cut pen, elevation faces with the projection pen, grids and furniture with their own pens); without a decoded table the previous fixed widths stay. The title (the level name and the scale) is
written with the bundled Liberation Sans (see [Fonts](#fonts)).
Revit stores text heights as cap heights of Arial; Liberation Sans and Arimo keep the widths of Arial but draw shorter capitals (1409 against 1467 of 2048 units), so they take the cap height of Arial when a stored
cap height is turned into a font size. A text then lands at the half-point size and width Revit writes with Arial (the
rst_basic sheet names print at 31.5 pt, not 33 pt), and only its capitals stay about 4% shorter. On the eight rst_basic
sheets this raised line-ink recall by 0.002 to 0.008 and precision by 0.003 to 0.012 against Revit's PDFs on Linux.
Elements are selected by their level
(`LEVEL_PARAM`); a wall without a location line or a column without a footprint is left out and counted by neither
selection nor drawing.

Circular generic annotations with one solid filled region, a solid circular border and one horizontal text run
print on their owning sheet or viewport. Geometry, colours, pen weight, text placement and instance transforms
come from the RVT family and view. Filled circles at the tested paper radii up to 16 points use the native
15-degree chords. The saved text frame controls caption wrapping and alignment. Arial and
Arial Bold captions use the font ascent and line height of the Arial layout at 384 dpi. The annotation crop uses the
saved paper offsets. This covers the sample's 41 help symbols, including the four on the rotated Site view.

## Fonts

A print embeds the Liberation fonts bundled with the library and reads no font installed on the machine, so it is the
same on Windows, Linux and macOS.

| Font of the file | Drawn with | Width |
|---|---|---:|
| Arial, and any text whose font is not listed here | Liberation Sans, in the same style | 100% |
| Courier New | Liberation Mono, in the same style | 100% |
| Arial Narrow | Liberation Sans, in the same style | 82% |
| Arial Black | Liberation Sans Bold (Bold Italic for italic) | 115% |

Liberation Sans and Liberation Mono have the advance widths of Arial and Courier New. No free font with the widths of
Arial Narrow or Arial Black could be bundled, so these are drawn with scaled glyphs under the line metrics of the
named font: most characters of Arial Narrow keep their widths, the glyph shapes of both differ.

`RVTIO_FONTS` names folders of font files that are used before the bundled ones, separated by `:` on Linux/macOS and
`;` on Windows, as in rvt-prt's `RVT_PRT_FONTS`. The document font is the first of `arial.ttf`,
`LiberationSans-Regular.ttf`, `Arimo-Regular.ttf` and `DejaVuSans.ttf` found there. A font without the metrics of Arial
is laid out by its own advances. Bold and italic text takes its own file, so replacing those styles also needs
`arialbd.ttf` and `ariali.ttf` (`arialbi.ttf` for both); without them the bundled face is used.

Liberation Sans covers Latin, Greek, Cyrillic and Hebrew. It has no Arabic, Armenian, Chinese, Japanese or Korean,
no `₽` or `₸` and few of the Cyrillic letters from U+0514 on. A character the font lacks prints as an empty box; to
print such a script, name a folder with a font that has it (as `arial.ttf`) in `RVTIO_FONTS`. `rvtio print` writes one
line to the error output for each missing character of a font, and one for each named font that is not bundled.

Text of regular Arial is measured the way Revit does it on Windows, in whole pixels at 384 dpi, from the advances of
the font it is drawn with and a small table of Arial line metrics. The hinted glyph widths of Windows are not
reproduced: a line can come out a few pixels (a pixel is 0.19 pt) wider or narrower than there.

## What is still not drawn

- **The crop region of a view**: a plan or elevation viewport whose view decoded a crop box draws the crop at the view's own scale (the frame is the crop rectangle, placed by the viewport offset); the axes the view was collected with must match the crop basis. A detail section (1:10 to 1:50) is drawn from its own file crop frame the same way, and a view without a decoded crop, with the crop region off or with a rotated basis keeps the whole-model frame.
- **The four details of A104**: the "Typical Wall Roof Connection", "Typical Floor Wall Connection", "Typical
  Foundation Detail" and "Typ. Wall Section" viewports are placed outside the page by the file, so they are laid
  out in a bottom row above their own decoded title labels, the way Revit places such callouts.
- **Viewport titles**: supported horizontal families supply the marker curves, label anchors, font sizes and wrapping.
  The viewport type controls title and extension-line visibility, and the viewport supplies the line placement.
  A label saved anchored at its bottom or middle grows a wrapped name upward from (or about) its baseline.
  A label of regular Arial is wrapped and aligned by its widths in the Windows Arial layout at 384 dpi, with the
  half-pixel inset of a centred title block label, as a title block label is, so that a name that fits the saved
  frame in Revit does not wrap here by a fraction of a point.
- **Schedule evaluation**: the block of a schedule view stores its visible columns (the "How do I" schedule of the sample
  stores Level, Topic, What view, Reviewed?; the revision schedule No., Description, Date; the planting schedule
  Type Mark, Common Name, Count), its shown sections with the title height, the merged title bands and the body rows
  with their stored texts. For itemized instance schedules with flat sorting, text, integer and Yes/No parameters,
  and integer equality or inequality filters, RvtIO evaluates the body from the stored instance values. This covers
  the sample's 40 rows in "How do I". Unsupported schedules retain their stored body grid.
  The Russian print UI culture renders evaluated Yes/No cells as «Да» and «Нет». Text cells keep their stored values.
  The title, merged instruction bands and ordinary column headings use supported saved cell styles. An authored title
  cell supplies the printed caption. The style stores cap height in logical pixels at 96 dpi. Regular Arial bands wrap
  using the corresponding unrounded em size. The printed font size is rounded to half points.
  Regular Arial cells position the entire text block from the saved size and alignment. The
  baseline and successive line spacing use the ascent and line height of the Arial layout at 384 dpi.
  Evaluated rows use a column's horizontal alignment when all of its stored data rows agree. The regular Arial
  12-pixel body style retains its print row pitch and baseline when the saved cells share that style, including
  schedules that fill otherwise empty stored cells from evaluated values and planting schedules whose rows
  are grouped by type. The grouped planting table uses a 17.25 pt row pitch, a baseline 12.60 pt below the
  row top and a 2.70 pt left inset for that saved style.
  In the planting schedule title, Revit 2022 centres the native line using a narrower width than its
  embedded PDF glyph advances. The difference varies with the title text and font size, and the
  RvtIO title still uses the embedded font's advances.
  Every per-sheet schedule instance prints at its instance origin with its decoded columns, show flags, grid and outline
  pens (the negative category ids they name, resolved against the Object Styles), title bands and body grid; revision
  rows come from the model revisions explicitly present on that sheet and pad to the fixed height stored in
  ScheduleSegmentRec. Liberation Sans and Arimo keep the advance widths and vertical metrics of Arial, so tables saved
  in regular Arial take the Arial cell layout under them too: header texts wrap inside their columns (a word longer
  than its column breaks between letters) and rows keep the 23-pixel pitch. For supported regular Arial revision styles, the saved header and body text cap heights
  determine the row heights using the measured Revit ratio of 23/12. Left-aligned and centered headings use
  their saved cell style, including when the title section is hidden. A 3 mm body cap height gives a 16.299 pt
  row pitch, and a 4 mm cap height gives a 21.732 pt pitch. Centered single-line revision headings
  use the Arial layout width at a 136-pixel em, scaled from a 98-pixel cap to the saved cap height. The saved
  PDF font size and glyph advances are used to draw the text. Multi-line revision headings remain unsupported.
  Planting rows group the placed instances by their resolved type (type mark with the T{n} fallback, common
  name from the type), with the stored leading empty rows and a header that wraps into its columns.
  A saved initial spacer interrupts the internal column rules between the headings and the grouped body rows.
- **The table grids of the title block family**: the linework, fixed texts and labels of the symbol are drawn, and the
  per-sheet schedule instances (revision tables, planting schedule, How-do-I table) print from their decoded view
  blocks; the symbol-embedded schedule template itself (the cached revision grid with GINFO_NOT_PRINTED) is left out.
- **Setbacks**: setback lines remain outside the supported property graphics. Supported property segment tags print their saved bearings and distances.
- **Analysis shading**: the generated analysis viewport uses graphics colours, graphics transparency, approximate
  dome shading and shadows from opaque model geometry. The supplied rendered image preserves Revit's rendering
  of appearance assets and full lighting.
- **Annotation elements**: plans print supported grids, dimensions, room tags and text notes from the owning view's
  decoded annotation data. Room-tag leaders support vertical attachments to a single centred label. Room area labels
  use the project area format and print the square-metre symbol as Cyrillic м² in the Russian print UI culture.
  A section mark prints only where its
  section answers to no view or to a plan at a scale no coarser than its own (wall-section callouts and fine
  details stay in their parent views), and a decoded front-cut polyline places the jogs. On an axis-aligned plan
  with annotation cropping disabled, the plan's `ExtentElem` supplies the continuous trace's endpoints as
  distances from the section's saved trace origin. The endpoints move along the first and last legs, and the
  trace can extend past the model crop. A trace without supported plan extents uses the stored front cut and
  clips to the model frame. A trace with no decoded points uses the available straight ray, and views without
  a section extent record leave no mark. A cropped plan with no extent of its own, whose crop meets the saved
  trace of a straight section, draws that section over the width of the section's own crop, keeping the head at the
  end it was at. The ink of the line is the draft pen of the Sections category (0.1 mm at every scale). Supported
  filled heads and tails use the section type's symbols and the placed viewport's detail and sheet numbers.
  A section or elevation view that stands upright shows the filled mark of another straight section that is square
  to it, in a view no coarser than that section allows: the section's trace must lie inside the line the view is cut
  along (the crop width where the view saved no cut line), its depth range must cross the view plane, and its heights
  must overlap the view's, unless the section is hidden in the view. The mark runs the crop height plus one inch of
  paper past each edge, narrowed to the heights of the other section, with the head at the top looking the way that
  section looks. A mark of one vertical leg in a plan keeps upright labels and a horizontal diameter through the head.
  Segmented section traces and view reference marks are outside the supported subset.

## Next steps

1. Decode the crop region of a rotated view and of a crop region switched off with live bounds, and the annotation crop that keeps titles and labels outside the model crop. Decode the record that places a viewport the file puts off the page. Decode the view-specific section extents, including the jogged Building Section and the short Level 2 stub.
2. Extend schedule evaluation to grouping, additional filters and computed fields.
3. Decode setbacks, spot elevations, and property tag leaders.
4. Extend datum support to left and dual level heads and additional head families. Resolve overlapping stair and detail viewports from their layout records. Recover the remaining footing and grade geometry and investigate residual interior edges and stair railing pieces.
5. Widen the same printing to the releases the reader supports in its own schema.
## Comparison with the reference export

Measured on the sample project `rac_basic_sample_project.rvt` against the reference export of the same file
(`rac_basic_sample_project.pdf`, six A1 pages):

**Measurement caveat.** Four of the six pages carry the drawing itself as a raster image: `get_image_info`
reports 81 tiles covering 100% of pages A101, A103, A104 and A105 (A102 has one near-zero-area image and is
effectively vector). Extracting a tile (A103, xref 142) shows the complete linework — walls, foundation hatch,
slabs, ground line. The vector layer therefore holds only part of the content: on A103 it has 461 in of
horizontals, almost all of them the dashed level rows and sheet/title rules, while the vector page A102 has
924 in. `rvt_prt compare` reads only `page.get_drawings()`, so on those pages it scores our vector print against
a partial layer. A rule accepted on that score alone is measuring an export artifact, not the reference print:
the horizontal-edge, buried-work and railing-diagonal removals were reverted for exactly that reason. Judging
those pages needs a raster-aware comparison (or a vector-only export of the reference).

`tools/parity/vector_precision.py` reports the precision of our stroked paths both ways, against the reference's
vector layer and against the whole page rendered at 200 dpi with its tiles (0.03 in tolerance). Measured on the
same six pages for `b12e943` and `392a967b` (the first number is the precision against the vector layer, the
second against the whole page, in percent):

| Sheet | `b12e943` | `392a967b` |
|---|---|---|
| A001 | 97.19 / 97.19 | 97.25 / 97.25 |
| A101 | 53.33 / 82.98 | 47.11 / 94.03 |
| A102 | 90.73 / 90.73 | 98.23 / 98.23 |
| A103 | 66.53 / 90.29 | 44.51 / 98.04 |
| A104 | 57.88 / 80.84 | 50.90 / 98.37 |
| A105 | 60.32 / 92.03 | 42.61 / 98.46 |

The vector-layer precision falls on the four tiled pages because the branch prints more of the drawing as strokes
(A103 from 62,160 to 98,464 samples, A104 from 77,575 to 114,959), and 98% of those strokes lie on reference ink.
On A102 and A001, where the reference has no tiles, both numbers agree and rose or held. A fall in the vector-layer
number on a tiled page is therefore not a regression; judge those pages by the whole-page number and the raster
score below.

**Other four sample models at `392a967b`.** Revit 2022 exported each printable sheet of rst_basic, rst_advanced,
rme_advanced and the Technical_school sample to its own PDF (`PDFExportOptions`, DPI300, one Revit run, one document
open at a time; rme_advanced E102 has no export). Pages are aligned at the bottom-left corner, the right 75 pt is
ignored, and the score is the `tools/parity/score.py` metric (100 dpi, ink below 140, 5x5 window). Mean recall /
precision over the 26 sheets with an export, `b12e943` against `392a967b`: 25.2 / 51.0 against 96.0 / 96.9.
Per model: rst_basic (8 sheets) 7.3 / 33.8 against 95.0 / 96.8, rst_advanced (9) 31.1 / 63.9 against 97.0 / 97.5,
rme_advanced (7) 38.8 / 56.0 against 96.4 / 96.8, school (2) 22.5 / 43.9 against 94.4 / 95.3. At 200 dpi the
`392a967b` mean is 93.1 / 94.2. That is far above the 62.4 / 85.4 mean recorded earlier in this document with a
scorer outside the repository; the cause of the gap was not traced.
The largest remaining gray error sits in a sheet with a general 3D view: rst_basic S001 (mean absolute gray
error 6.7 at 100 dpi, 15.6% of the summed error of the 26 sheets), where the steel framing printed light because
Revit shows its dark material colour; the view is Realistic. With the appearance-asset colours and the Realistic light
(see 3D views) S001 is 5.1 (12.4%), S202 4.2 to 3.8, and the mean gray error of the 26 sheets 1.655 to 1.573; no
other page changes outside the print stamp. The ink score does not follow: at ink 140 the mean over the 26 sheets is
96.0 / 96.9 against 96.1 / 97.0, S001 88.64 / 92.92 becomes 88.49 / 90.67 and S202 recall 94.75 becomes 93.38. The lit
Realistic tones lift faces that Revit draws dark above the ink threshold. What is left on S001 is the wood: the deck
at the upper right is dark brown in Revit and pale yellow here, because the Hardwood texture is not in the file.
rme_advanced M601 had the same kind of error (4.32, 9.8%) because Revit shades the duct faces by orientation and
draws cast shadows where the print drew one flat tone. With the saved light of the view (see 3D views) its error
is 3.11 (7.2%), recall / precision at ink 140 go from 94.59 / 95.23 to 95.79 / 97.11, and the mean over the 26
sheets from 96.0 / 96.9 to 96.1 / 97.0 (mean gray error 1.702 to 1.655). The other 25 pages are the same outside
the print stamp.

In A104, the soil hatch in West and Building Section uses the same six drafting grids as the Revit DXF.
Revit's High and Presentation PDF exports rasterize these views at 300 and 600 dpi respectively. The same
hatch shifts by up to 0.36 pt between those exports in sampled patches. At 600 dpi the Revit hatch and the
RvtIO tiling pattern align to within one raster pixel in the same patches, with no vertical shift.
Native Revit 2022 variants change the soil cut pattern to a continuous diagonal grid and to a mix of that
grid and the six dashed grids, both in RGB (160, 40, 90). At 600 dpi and a three-pixel tolerance, the colored
ink scores 96.65–98.65% recall and 99.45–100% precision across sampled patches in A104 West,
A104 Building Section and A105 East.

In the A104 print at `a393873a`, 105,382 samples miss the Revit PDF's vector layer in `rvt_prt`.
Of those, 78.34% fall within four pixels of thin Revit raster ink at 144 dpi. The samples include
fine rail strokes in West and the outlines of glazing and other model geometry in Building Section.

On the six sheets printed at `2430ae0a`, the default `rvt_prt` tolerance of 0.03 in leaves
106,395 vector misses on A103, 107,866 on A104 and 118,223 on A105. At 144 dpi, the same tolerance
reaches reference raster ink below gray 140 for 86.71%, 77.96% and 95.98% of those misses respectively.
On A101, the curved RPC rims increase the flattened outline length from 47.57 to 47.59 paper inches.
`rvt_prt` increases its sample count on those rims from 6,528 to 8,400 because it subdivides the
curves before sampling. Only 377 curve samples fall within the vector-layer tolerance of the reference.

**Raster score and residual attribution.** The scorer is `tools/parity/score.py`: render both PDFs at 100 dpi,
take ink below 140, keep the thin line ink `ink & ~erosion(ink, 3x3)` and match it with a 5x5 square. On the same
print it gives, page by page (A001, A101–A105): recall 98.65, 94.49, 94.10, 95.90, 96.27, 92.55% and precision
99.05, 93.22, 96.84, 93.48, 95.55, 93.59%; tone correlation 0.96–1.00 over the inked blocks. `--self-check`
erases our thin lines and fails unless recall falls, so the metric cannot pass by ignoring thin strokes. At
100 dpi many one-pixel lines of the reference raster render lighter than 140 and drop out of the reference side,
so a correct thin line of ours can score as unmatched. The
residual is not missing geometry in most places:

- A105 scores 97.6/97.7% at 200 dpi and 98.8/99.7% at 300 dpi. Its largest gaps at the 100 dpi grid are thin
  lines that alias between pixel centres when our vector output is resampled, while the reference keeps them in
  its embedded raster. Nothing in the drawing is absent.
- On A101 the worst blocks (recall 4–37%) lie inside the Solar Analysis study. Each candidate source was
  measured and rejected: the decoded site contours ink there only as scattered lines (recall +0.00%, precision
  −0.26%), the pad faces project elsewhere in the view, and the terrain mesh boundary and its creases add ink
  the reference does not carry (recall +0.01% with precision −1.08% for the boundary, recall +0.1% with
  precision −1.2% for breaks above 60°). The remaining gap is the reference's own resampled raster: the
  anti-aliased edge of its 3D model, the model's stipple and tonal shading, and thin annotation lines.
- On A103 one block at the lower left (0% recall) is the topography's cut cap: a 13 m × 0.21 m section polygon
  at the section plane (world X −13.6…−12.3 m, Y −2.18 m, Z 0.83…1.04 m), drawn by us as an unhatched face while
  the reference fills it with a fine hatch. Its pitch does not match any decoded cut pattern (the site cut pattern
  is a 6.35 mm brick, the concrete cut pattern 6–11 mm, both sub-pixel at 1:100), so the pattern itself is still
  undecoded. The larger A103 gaps sit in the South elevation, where the guardrail's five horizontal bars are
  decoded (100 mm pitch, view depth −18200) but the occlusion pass drops them. Instrumenting the pass with the
  decoded polygons shows what actually covers each bar: only the railing itself (element 566588, faces 3 mm nearer
  at −18203) and its nested symbol (566589, 14 mm nearer at −18214). The clad wall (427092, "Wall - Timber Clad")
  does not reach the bars: its two faces span x = 13.06–13.26 m and z = −1.2…2.7 m, while the bars run at
  x = 7.06–13.06 m. The floor slab (550255, "Generic 150mm") spans the bars' x but sits at z = −0.70…−0.55 m,
  below them, and grazes only the bottom rail at z = −550. Exempting faces of the railing assembly
  (categories −2000126/−2000127 within 15–20 mm of the bar) restores the bars: A103 recall 95.8% → 96.1% and
  A001 98.6% → 98.7%, but A104 precision falls 95.6% → 93.8% for +0.3% recall and A105 falls 92.6% → 92.3% at
  93.6% → 93.3%, so the net score drops. Restricting the exemption to horizontal bars keeps A103 at 96.1/93.4%
  and A105 at 92.9/93.3%, yet A104 still pays 95.6% → 93.7% precision for the same +0.3% recall: the extra ink
  is the same bars drawn where the reference hides them (e.g. around 540–620 × 324–350 pt in the West elevation,
  where the bars of a lower railing coincide with a wall face). The occlusion stands. The duplicate copies are
  handled instead: the elevation merges the horizontal railing bars that project within a millimetre of each
  other and keeps the nearest copy, which lifts A001 98.6% → 98.7% and A103 95.8/93.4% → 95.9/93.5% without
  touching the other sheets (see the changelog).

- Why the reference shows the A103 bars but not their A104 counterparts. Instrumenting both views shows the
  added ink splits the same way: on A103 the un-hidden bars are 2171 pixels on the reference and 2173 off it, on
  A104 1149 against 1456; A104's off-reference ink is concentrated on the **bottom rails**, which the reference
  hides behind the solid base band while the thinner bars between the posts stay visible. The railing's materials
  are opaque — "Stainless Steel 1" and "Iron Gray" both decode transparency 0, so no glass pane is involved and
  the see-through rule cannot separate the cases. An extent-based exemption (the covering face must match the
  bar's own projected rectangle within 2 mm) leaves A103 at 95.9/93.5% and loses A001 0.1%: the covering face is
  a panel taller than the bar, not the bar's own strip. The reference draws railing rails as symbolic elevation
  lines, which is why its bars survive their own solid; reproducing that needs a railing-specific display rule
  rather than an occlusion exemption.

- The railing carries no symbolic elevation data to decode. Its type (490129, `StairsRailingAttr "SH_1100mm"`)
  stores no family and no geometry, and both railing elements (`566588 BaseRailing`, `566589 BaseRailingSym`)
  report zero `ViewFacingLines` and zero `Edges` while their 100–106 faces are the modelled rails. 118 other
  elements in the same file do carry view-facing lines (doors, planting), so the decoder is not the limit: the
  railing simply has none. The rails exist as faces. What hides them in the South elevation is the midpoint test:
  the bar runs from x = 7.06 to 13.06 m with its midpoint at 10.06 m, exactly behind the post at 10.05–10.07 m,
  so the whole bar is dropped. Clipping the bar around the railing faces it crosses restores it between the posts
  (the sheet now matches the reference's segmented bars) and measures A103 96.0/93.2% for the clip alone and
  96.2/93.2% with a 2 mm filter that drops clipped spans running alongside another rail. Both variants still cost
  A104 1.8–2.0% precision (96.6–96.7% recall against 95.6%) and A105 0.3%, because the bars that land beside a
  solid rail (A104's mid-rail) are not within the 2 mm filter either. The net score drops, so the clipping is
  reverted; a faithful fix has to clip per span against the real 3D occluders of each bar copy, not against the
  assembly's projected faces.

- Per-span clipping against every nearer face (the step above) measures A103 96.4/92.6%, A104 96.6/93.7% and
  A105 92.8/93.0% against the baseline 95.9/93.5, 96.3/95.5 and 92.6/93.6: recall gains 1.0 point in total and
  precision loses 3.3, so it is reverted too. The spans the reference omits are the bars that sit inside a solid
  rail — their projection is covered but their ends, which stick out a millimetre, survive a polygon clip. Only a
  point-in-solid test against the railing's B-rep shells can drop them; the decoder has no such test today, and
  the projected-polygon approximation cannot separate a bar inside the rail from a bar beside it.

- The point-in-solid test was built and answers the question. Ray casting (Möller–Trumbore, one oblique fixed
  direction, parity counted per shell so overlapping shells cannot cancel) over the railing's B-rep shells works:
  a shell's centre tests inside, a point 30 m away outside, and the 15 + 14 closed shells of `566588`/`566589`
  reduce to 379 triangles. Wired into the span clip it drops **nothing**: over the whole document not one railing
  bar span has its samples inside a railing shell, and the score equals the plain span clip (A103 96.4/92.6%,
  A104 96.6/93.7%, A105 92.8/93.0% against the baseline 95.9/93.5%, 96.3/95.5%, 92.6/93.6%). The bars the
  trial introduced lie outside the railing's own mass. The solid test was reverted.

- A Revit 2022 export of A104 at 600 dpi with a blue projection override on railing 933840 identifies the
  balcony bars in West. Hiding that railing removes the same bars. All 487 sampled DXF railing segments in
  the West comparison window have a PDF stroke within 0.24 pt in RvtIO. The sampled long horizontal RvtIO
  railing strokes also matched the DXF at that tolerance. The 3.175 mm model bars have paired DXF tangents
  0.09 pt apart at 1:100. Widening the single analytic stroke to cover both tangents lowered A104 raster
  precision from 95.40% to 92.84% while recall rose from 96.90% to 97.30%. In the full West crop it also raised
  the error against both the supplied PDF and the 600 dpi export, so the wider stroke was reverted.


- In Building Section the native DXF places the eight upper balcony cables of the same railing at
  intervals of 2.835 pt on paper, with tangent pairs 0.090 pt apart and cut back to the same support.
  At the right-hand end, the RvtIO PDF's eight 0.283 pt strokes lie within 0.06 pt of the paired
  tangents. The supplied raster and a fresh 600 dpi native export differ in apparent width and
  center. Widening the strokes symmetrically in a PDF crop lowers both errors slightly. Moving the
  widened stroke 0.045 pt in either direction improves one export and increases the error in the
  other. The native tangent positions give the geometric target in this region.

- [Retracted attribution: the 346-389 x 1058-1102 pt block is the solar-panel array of the Longitudinal Section
  (view 247014), not a slab edge or a hatch. The material-pattern measurements that were tied to it below are
  history only; the panel strokes are a projection/visibility question in that view.]
- The slab's compound layers carry no cut pattern either. Element 512683 is a `Floor "Timber Suspended Floor"`
  (type 185144) with two host layers: layer 0 material 713090 "Interior finish" and layer 1 material 185148
  "Rendering appearance not upgraded". Layer 0 decodes a surface pattern only (429, twelve dashed segments at
  0.0067 ft = 2.0 mm), layer 1 decodes no pattern at all; neither has a cut pattern. The observed 12–14 px
  courses at 1200 dpi (0.25–0.35 mm) are a sampling beat, not a pattern: the 2.0 mm pattern is 0.02 mm on paper
  at 1:100, which is 0.945 px at 1200 dpi, and a 0.945 px period aliases to a beat of 1/(1−0.945) ≈ 18 px — the
  same order as the measured 12–14 px. The reference's texture is therefore the resampled 2 mm pattern, and the
  closest decoded pattern would print as a near-solid band rather than reproduce that texture. No decoded
  pattern matches the visible pitch, so nothing is applied and the print is unchanged.

- A105's largest zones (page y 1318–1382 pt, x 288–475 pt) are the East elevation's guardrail, not a raster
  artifact. At the scorer's 100 dpi the band loses 54% of its reference strokes, while a 400 dpi crop with the
  same 0.5 mm tolerance finds nothing missing: the difference is thin grey strokes whose antialiasing changes
  with the sampling grid. The 600 dpi comparison does show one real difference: the reference draws the
  guardrail's middle rail as a solid dark band, we draw only its two thin edges. Filling the railing's faces
  with their material colour (Iron Gray decodes `HasShadingAppearance` with no render appearance and zero
  transparency) was tried two ways and both lost precision: all railing faces gave A103 95.9/93.1%, A104
  96.4/93.1%, A105 92.6/92.9% with tone correlation 0.94 on A105, and restricting the fill to the thin rails
  (10–120 mm projected height) gave A103 95.8/93.0%, A104 96.3/93.6%, A105 92.5/93.0%. Neither raised recall, so
  the fill is reverted.

- Restricting the same fill to faces flat to the view (`facing > 1 − 1e-9`) changes nothing: the renderer defines
  `facing` as the magnitude of the normal's dot product with the view direction (`Math.Abs(...)` at line 854), so
  front and back faces both read 1 and the test cannot tell the visible side from the hidden one. Measured A103
  95.9/93.1%, A104 96.4/93.1%, A105 92.6/92.9% — the same numbers as the unrestricted fill. Separating the
  visible side would need a signed facing, but even then the fill covers the A104 railings that the reference
  leaves as thin lines, so the rule would have to key on the rail profile, not on the view direction.

- The rail profile does not separate the two either. A histogram of the railing faces flat to the East elevation
  (normal along the view) gives four profile heights in every `SH_1100mm` railing: 1297 mm and 1050 mm panels,
  a 50 mm rail, and strips of 0.4–2.7 mm. Element 933840 (the East guardrail) adds 416 strips of 0.4 mm, 566588
  (the site railing) 16 strips of 2.7 mm; both carry the same 50 mm rail. The earlier "thin rails" fill already
  tested exactly this profile: with the 10–120 mm window the only matching faces are the 50 mm rails, and that
  run measured A103 95.8/93.0%, A104 96.3/93.6%, A105 92.5/93.0% — recall down and precision down. A narrower
  40–60 mm window selects the same faces, so the test is already covered and the profile hypothesis is refuted.

- Resolution separates the alias from the geometry. Scoring the same print at 100, 200 and 300 dpi with the
  match radius scaled to the same 0.5 mm gives (recall/precision, A001…A105): 98.7/99.1, 94.2/93.2, 94.0/96.9,
  95.9/93.5, 96.3/95.6, 92.6/93.6 at 100 dpi; 97.2/98.5, 93.3/98.3, 96.1/98.4, 93.1/94.5, 95.5/95.8, 97.6/97.7 at
  200 dpi; 98.6/99.4, 27.7/97.3, 97.4/98.7, 95.5/98.0, 97.3/99.6, 98.8/99.7 at 300 dpi. A105 climbs to 97.6 and
  then 98.8, so its 7.4% is almost entirely the resampling of thin reference strokes. A101's 300 dpi figure
  (27.7%) is not usable: the reference page is a raster whose effective resolution caps below 300 dpi, so the
  comparison collapses; at 200 dpi A101 still lags at 93.3%, together with A103 at 93.1%. Those two pages carry
  the real gap.

- A101's largest block is not the property line. The saved property curves (`Element.SitePropertyCurve`) were
  projected into the shaded study twice, at z = 0 and at the terrain surface (sampling the toposurface triangles
  for the height) with the depth test. Both draw the boundary as a thin curve along the site edge — the same
  curve the reference shows at the foot of the green area — but neither reaches the meander: A101 recall stays at
  94.2% while precision falls from 93.2% to 92.8% (z = 0) and 92.7% (terrain height). The meander is a small
  closed stepped polygon about 9 × 14 mm on paper, whereas the property line is a long curve around the whole
  site. The terrain faces carry no inner loops either (`411452`, `490318`, `523063`, `800334` all report zero),
  so it is not a hole in the surface. Pads, contours, mesh breaks and holes are now all excluded by measurement;
  the element behind the meander is still unidentified, and every candidate projected so far adds ink without
  covering the reference's line.

- The meander is a closed stepped loop in the terrain, not a decoded boundary. With the solar-study camera
  (view 959071: origin 53.0/−141.0/161.7 ft, right 0.8849/0.4658/0, up −0.3837/0.7290/0.5668, factor 0.610 mm per
  foot, anchor 547.6/446.9 mm) the meander's page box 486.9–504.8 × 411.6–433.5 mm inverts to world ≈
  (−50, −133) ft at ground height. Only the two topography elements project into that box; no other element does.
  The property line runs through it — the site corner at (83.4, −135.5) ft projects to page (494, 399) mm — but at
  that place the reference draws a small closed loop (about 9 × 14 mm) while the six decoded property segments
  form the large site polygon and only a single straight segment crosses the box. So the loop belongs to the
  toposurface display (a contour loop or a subregion border), and our renderer draws no terrain edges at all;
  the contour sweep was measured earlier and added ink without matching. The meander remains unidentified.

- Enumerating the toposurface display records closes that lead too. The decoded data holds contours per
  topography element only: within 25 ft of the inverted meander position there is exactly one contour, at
  elevation −16.4 ft, a 40-point line that follows the western site boundary (`(-81.5,-169.3) (-81.7,-169.2)
  … (-81.6,-157.5)`), duplicated identically in both terrain copies `411452` and `800334`. That is a long open
  boundary line, not the meander's small closed stepped loop. No topography element is hosted, so no subregion
  boundary is decoded (`host = −1` on `411452`, `490318`, `523063`, `800334` and on the pads), and the file has no
  view-keyed display record for the 3D view (`PlanOutlineAnnotations` has no entry for 959071). The meander's
  source is therefore not in the decoded data; reproducing it needs a Revit-internal toposurface display record
  that the reader does not extract.

- The A101 tone gap is local shadow, not a global gradient. Per 8 × 8 block at 100 dpi the largest errors sit in
  the solar study, where the reference is far darker than us: block (1642, 288) reads 61 against our 187, block
  (1636, 386) reads 44 against 151, and (1699, 564) 138 against 231. Those are the kerb band and terrain patches
  that cast shadows darken in the reference. A fit over the whole study gives `ours = 0.789 · ref + 21.5`
  (residual 34.1 against 35.5), i.e. a lifted floor and compressed contrast. Moving the ambient floor
  (`SolarStudyOverlay.LightFloor`, 0.2 + intensity/100 · sunZ²) both ways makes the score worse: 0.1 gives A101
  93.3/92.7% with tone MAE 2.7, 0.3 gives 93.4/92.3% at 2.7, against 94.2/93.2% at 2.6 for 0.2. The global term
  is already at its best measured value, so the remaining tone error is the accuracy of the cast shadows
  themselves, not the gradient.

- The A101 shadow caster set is complete; the residual is the shadow's edge. Instrumenting `AddCaster` with the
  owning element and logging the hits over the kerb band (page 579,492 mm) names two casters: the retaining wall
  `599841` (`SWall "Retaining - 300mm Concrete"`, 19 hits, sun-projected box −205.6/−115.8 … −196.1/−106.9) and
  the RPC car `950367` (`M_RPC Beetle`, 686 faces, many small hits). Both are legitimate and both are in the
  caster list. The shadow does land on the band, but its edge sits two to three millimetres from the reference's:
  at (576,494) mm we read 120 against the reference's 151 (we are darker there), while at (579,492) we read 163
  against 76 (we are lighter). So the shade strength is now right and the caster set is right; the difference is
  the projected position of the shadow boundary, which follows the saved sun direction and the caster geometry.

- The sun vector is not the cause of the shadow-edge offset. Rotating the study's sun azimuth by ±3° and ±6°
  (an environment hook in `SolarStudyOverlay`) moves the A101 tone mean absolute error only between 5.095 and
  5.111 against 5.101 for the unrotated print — noise, and in the direction that would need about 30° to shift a
  shadow by the observed 2–3 mm, which would visibly change every other shadow in the study. The ephemeris is
  therefore not offset; the residual is the shape and softness of the shadow itself (the reference renders a
  feathered edge, ours is hard, and the caster set only approximates the building mass). The hook is removed.

- Feathering the shadow edge does not help either. A separable box feather over the cast-shadow mask, applied to
  the same receivers, gives A101 recall 94.3% at radius 1 and 94.2% at radius 2, against 94.4% unfeathered, with
  the tone MAE unchanged at 2.5 for all three and precision unchanged at 93.2%. The softer edge only removes
  pixels from the ink set, so the metric prefers the hard edge; the reference's penumbra is not what the score
  rewards. Reverted.

- The shadow-caster plane fit is a measured dead end. A face of a triangulated surface can be warped, and the
  stored normal then puts its plane through the first vertex up to 7.3 mm off the other vertices (element
  `701300`, the site surface, 1435 such faces). Fitting the plane to the ring's own winding and anchoring it at
  the centroid halves that (3.6 mm), but the reference's shadow follows the stored normal: A101 recall 94.4% ->
  92.5%, precision 93.2% -> 92.7%, tone MAE 2.5 -> 2.7. Reverted. The warped quad is a triangulated surface
  whose fold a single plane cannot represent, so the anchor stays at the first vertex.

- A solar study casts shadows from transparent surfaces too. The caster test was opaque-only, so the windows and
  the PV array's glass top (material `772432`, transmits) never entered the shadow pass. In a view with a
  solar-study shadow pass the test now ignores transmission; the added window shadows land down-right of the
  facade, on page 1555-1627 x 360-389 pt, where the reference is inked. Measured: A101 recall 94.4% -> 94.5%,
  precision 93.2% and tone MAE 2.5 unchanged; A001 and A102-A105 unchanged. Ordinary shaded views keep the
  opaque-only shortcut.

- Rendering the cast shadows after the sun-path dome raises A101 recall but costs precision. The dome blends
  75 % yellow over the model, which lifts a shadowed pixel to nearly the lit tone, and applying the shadow pass
  after the dome restores the contrast: A101 recall 94.4% -> 94.9% with 775 more reference ink pixels matched.
  The same pass overshoots that block: it carries 58.2k dark pixels at 600 dpi against the reference's 47.6k
  (the base print has 15.2k), and 196 of the new ink pixels lie outside the reference's strokes, so precision
  falls 93.2% -> 93.1%. Not kept.

- [Corrected attribution, verified on the whole page: the 346-389 x 1058-1102 pt block is the solar-panel array of
  the Longitudinal Section (view 247014, `3 Longitudinal Section 1:100`), not the Typical Wall Roof Connection.
  The full-page A103 render with the block marked places it inside that viewport at the ground left of the house,
  and a 400 dpi crop shows a tilted panel field with its cell grid, frame and support legs; the elements there
  are `800325` (`SunModule SW 245`, 667 faces) and `800331` (2668 faces), as the later entry already records. The
  chain that follows was built by inverting view 958303's placement; that inversion mixed sheets A103 and A104
  (the roof connection prints on A104), so its roof-cut, filled-region, VarSketch, cut-pattern and ObjectStyles
  conclusions do not describe this block. The format facts collected there stay valid on their own and are kept
  here without the A103 binding: view 958303's graphic overrides (class 2104) and filter overrides (1886) carry no
  patterns and it owns no hatch element; `FilledRegion` (1860/1862) blocks name pattern ids but carry no decoded
  curves, and `VarSketch` (4065) GReps are curve-only and drop out of `BuildGeometry`; `GraphicsStyle` (2046) and
  `Category` (629) records name no fill pattern, and no `ObjectStyles` block (2592-2595) exists in the scanned
  streams. The panel strokes are a projection/visibility question in view 247014: make a native DXF of that view
  with XDATA ownership and trace the edges through collect -> consolidate -> hidden-line cull -> crop -> PDF.]

- The A101 kerb-band edge is not depth-driven. Sweeping the caster/receiver clearance (`blocker - receiver`) from
  1e-6 ft to 0.1, 0.5 and 2 ft leaves A101 at 94.5/93.2/2.5, then 94.3/93.2/2.5 and 94.3/93.1/2.5, so no bias
  moves the boundary toward the reference without losing recall. Sweeping the shadow divisor from its calibrated
  60 to 75 and 100 gives A101 94.4/93.2/2.5 and 94.3/93.2/2.5: the tone mean absolute error does not improve
  because it is dominated by inked blocks, not the large flat shadow areas. Both sweeps reverted. The divisor 60
  (`4c22a28`) is an empirical calibration on this file, not a derived constant; treat it as a parameter.

- The visible shadow difference at the kerb is the reading of the RPC planting shadows. A 600 dpi crop of the
  band (1580-1710 x 230-360 pt) shows the reference's tree shadows as branch-shaped cutouts at the texture's
  alpha, while ours are the opaque billboard outline: solid black blobs with blocky edges. Revit shapes an RPC
  shadow by the render appearance's alpha channel; the reader decodes the RPC placement and silhouette but not
  the texture, so no shadow setting can reproduce the branch gaps. This is a data gap (the RPC bitmap), not a
  tone or edge setting.

- The RPC bitmap is not in the file. Scanning the decoded chunk stream for the planting families' RPC identifiers
  (`RPC-16-G2VH-N100-5X50-0000-ST1L-LVER-AU` and the other 30 occurrences) finds them as UTF-16 parameter strings
  in chunks 25, 31 and 198, and no PNG or JPEG magic within four kilobytes of any occurrence. The alpha texture
  lives in the external ArchVision/RPC content, not in the project, so clipping the planting casters by the alpha
  is impossible from this file; no shadow setting can recover the branch gaps. This closes the RPC-shadow lead.

- The ObjectStyles table is not in the scanned block streams. The schema names classes 2592 `ObjectStyle`, 2593
  `ObjectStyleKey`, 2594 `ObjectStyleId` and 2595 `ObjectStyles`, but a class-gated scan of every block in the
  record chunks reports zero of all four, and `coverage --trace` finds no root record for `ObjectStyles`,
  `ObjectStyle` or `DisplaySettings` either. The project display table therefore lives in a document-level graph
  the reader does not parse; there is no block to read and no field to map to a category cut pattern.

- Global pen scaling cannot trade width for recall. Multiplying every stroke at or below 0.12 mm in `PdfDocument`
  by 1.3 raises recall to A103 98.2%, A104 98.0% and A105 93.6%, but precision collapses to 72.7/75.5/85.5
  because the antialiased halo of a wider line crosses the ink threshold and adds far more off-stroke pixels than
  the reference has; 1.1 still gives A103 97.1/83.1 and A104 97.2/85.7. Reverted, but the conclusion drawn from it
  here was wrong: the recall gain shows the panel/railing strokes are present and rendered lighter and thinner
  than the reference raster, while precision fell only because the ink mask counts our added antialiased halo.
  The scorer cannot judge width, so width changes must be shown with both numbers and decided on crops and line
  ownership, not on the score alone.

- The scorer is not the only judge. `raster.py` computes line ink for our print as well (`ink & ~erode(ink)`), so a
  line drawn inside a filled shape scores 2.7% while the same line alone scores 100%. When the line score and the
  all-dark-pixel recall disagree, decide by crop and line ownership; neither number alone is the goal. Repeat
  prints of one tree differ only in the title block's date stamp (x 2330-2339, y 1508-1531 pt on A001, A103 and
  A104); mask that rectangle before calling a change real.

- The A103 panel block is now attributed natively. A DXF export of view 247014 (Longitudinal Section) carries the
  element id and category in XDATA: the two inserts read `800329`/`800350`, type `776839`, category `-2001040`,
  and their blocks hold 31 and 14 `LINE` entities in view coordinates (x -13581..-12271, y 424..1030 mm) - 45
  segments. Hiding `800329`/`800350` in the view and re-exporting removes exactly those two inserts and nothing
  else, so Revit attributes the panel linework to them.

- Stage trace for those panels: after projection and `DedupeEdges` the panel carries 236 edges, and the
  hidden-line pass keeps only 4 because it drops an edge whole when its midpoint is covered; the occluders are the
  panels themselves (`800329` 893 and `800350` 899 midpoint hits) - a tilted array hides its own far end. Clipping
  each edge by the covering polygons and re-testing depth at every span's midpoint raises the panel output to 35
  spans (reference 45) and the sheets to A103 96.4/91.2, A104 96.9/93.7 and A105 92.9/91.2: recall +0.5..+0.6,
  precision -1.9..-2.4, tone MAE 3.0/2.9/3.4. The "recall up without precision loss" rule rejects the change, so
  it is not committed; the remaining error is the per-span depth used for non-planar faces (`MinDepth`), which
  still over- or under-covers slivers between the array's triangles, not the midpoint rule alone.

- Barycentric depth for the non-planar occluder triangles does not recover the precision. Replacing the per-span
  cover depth with the depth interpolated from the projected triangle's vertices (fan triangulation, weights from
  the span midpoint) gives A103 96.6/91.3, A104 96.7/93.7, A105 92.8/91.1, tone MAE 3.0/2.9/3.4 against the
  span-clipping variant's 96.4/91.2, 96.9/93.7, 92.9/91.2. The precision loss stays 1.9-2.5 below HEAD, so
  `MinDepth` was not the cause: clipping by the per-face covers adds spans the reference does not draw (the
  covers are triangle-wise and leave slivers between their edges, and Revit's hidden-line selection is not a
  per-face union). Not committed. The native DXF's 45 panel lines are the ground truth for the next comparison:
  each of our spans must be matched to a DXF line, and only spans with a reference counterpart should print.

- Restricting the span clip to self-occlusion collapses the sheets and is wrong. Clipping only by the covering
  faces of the edge's own element, with the old midpoint drop for every other occluder, gives A103 80.0/92.9,
  A104 72.9/95.6 and A105 73.2/89.5 (tone 3.6/4.0/4.5). The cause is in the gate, not in the clipping: for almost
  every element its own faces cover its edges' midpoints, so the branch either drops the edge or clips it to
  nothing, while unrelated covers then remove the remaining spans. Reverted. The panel spans must be compared to
  the 45 native DXF lines offline; a runtime whitelist of those lines would not generalise and is not added.

- Clipping by the occluding element's projected silhouette (convex hull of all its faces) does not recover the
  precision either. Replacing the per-triangle covers with per-element convex hulls gives A103 96.3/91.5,
  A104 96.8/93.9 and A105 92.9/91.4 (tone 3.0/2.9/3.3) against HEAD 95.9/93.5, 96.3/95.6, 92.6/93.6. Recall rises
  0.3-0.5 and precision still falls 1.7-2.2. The added ink is the short visible stubs of edges that cross an
  occluder: Revit's embedded 321 dpi raster does not resolve them at the scorer's 100 dpi, so they count as
  unmatched ink even though the geometry keeps them. This is the scorer's thin-stroke limit, not a missing
  hidden-line rule. Reverted; the silhouette variant was the last geometric variant tried.

- Native hide controls close the A101 meander's linework lead. In view `959071` hiding terrain copy `411452` and
  re-exporting removes exactly 15 polylines: the site outline (66, 38, 88, 81 and 1454 vertices) and contours on
  `C-TOPO-MINR-OTLN`/`C-TOPO-MAJR-OTLN`, all open and none a small closed stepped loop; hiding `800334` produces
  a byte-identical DXF (59,674,996 bytes). The view has no visible `OST_Lines`, `OST_SiteProperty`,
  `OST_SitePropertyLineSegment` or `OST_SiteRegion` element - only five entourage RPC elements. The reference A101
  study is an embedded 321 dpi raster, so the meander is a shaded-render feature of the terrain (a crease or
  shadow edge), not exported linework. The next lead is the study's terrain crease edges (dihedral angle) in
  `ShadedViewport`, not another element scan.

- Generic terrain crease edges do not reproduce the A101 meander. Building the topography edge map in view
  959071 gives 2397 shared edges and 8160 adjacent face pairs; the dihedral distribution is dominated by smooth
  facets (5114 pairs at cosine 0.9-1.0, 2586 at 1.0) with a small sharp tail (169 pairs below 0.5). Drawing those
  169 creases (194 projected segments) into the surface edge ink leaves A101 unchanged because the sun-path dome
  paints 75 % yellow over the model and lifts a 0.1-0.3 mm black line to about grey 191, above the ink threshold;
  drawing them as vector lines after the image gives A101 94.6/93.1 (+0.1 recall, -0.1 precision), so the rule
  rejects it. Reverted. The meander is a specific bold fold of the study, not the set of all sharp creases;
  reproducing it needs a depth-tested, dome-aware edge pass, not another threshold.

- The A103 South railing exports as a whole symbol, so the DXF gives geometry, not masked visibility. The view
  holds 20 railing and top-rail elements; hiding `566588` (`SH_1100mm`) removes 6 floor-outline lines and one
  `A-FLOR-HRAL-OTLN` INSERT whose block `Railing - Railing-566589-South` carries 64 lines: horizontal bar pairs
  at y 0, +-100, +-200, +-300 and +400 (two profile edges 3.2 units apart) spanning x 7074..13049, plus posts.
  Other railings are byte-identical in the South export. Disabling the baluster clip in `OccludeEdges` leaves A103
  unchanged at 95.9/93.5 and costs A104 96.3 -> 95.6 and A105 92.6 -> 91.1, so the A103 railing deficit is not
  that clip. The DXF cannot show which bar spans the print keeps because the railing is a block reference; the
  masked result exists only in the raster.

- A native Revit PDF of the A103 sheet pins the railing deficit to the draw stage. Exporting the sheet with
  `PDFExportOptions` and then hiding `566588` and re-exporting shows the railing band at x 938-1108 pt, y 428-466.
  Sampling a column at x ~1000 pt finds 14 dark bands in Revit's print, including eight evenly spaced bars at
  y 432.8, 435.7, 438.6, 441.4, 444.2, 447.1, 449.9 and 452.8 pt, while our print shows only six bands and just
  one bar line at 444.1. The stage trace for the same view (247014's sibling, South 98984) has the bars in the
  edge set: 26 horizontal railing edges survive occlusion and 23 reach the content (y 2800..3600 in 100 mm steps),
  so collection and hidden-line removal keep them. A dash audit shows no railing edge uses a styled dash - the
  only `ViewLineStyleId` dashes are windows (`198349`) and doors (`2028`) - so the fragments come from the draw
  path or from overlapping fills, not from the railing's line style. Instrumenting the draw call of these bar
  strokes is the next step; the native PDF and the two DXF exports are kept as ground truth outside the repo.

- The draw-path instrumentation contradicts the "fragmented bars" reading. Every railing bar in `content.Edges`
  reaches `visibleEdges` and is drawn as a full segment: two halves per bar at x 7076..9912 and 10212..13050
  (lengths 2836 and 2838) at width 0.10 mm, 51 strokes in total, with no mask clipping (`DetailBreaks` count 0)
  and no styled dash. The earlier 12-run "dashes" were measured at page y 443.5 pt, which is not where those
  strokes land: the logged page coordinates put the y 2800..3600 bars at 465-474 mm from the page bottom
  (331-390 mm across), while the native print's eight bars sit at a different page row. The comparison must first
  reconcile the viewport placement (the South content origin and any crop offset) before any bar is called
  missing; the current evidence is that the bars are drawn whole.

- Reconciled on the page: the upper balcony railing matches Revit row for row (twelve rows at y 340.4-367.3 pt
  against 340.7-367.7, within 0.3 pt), so the South placement and scale agree there. On the lower balcony Revit
  has eight evenly spaced bars at 432.8..452.8 pt, while only one of our rows (444.0) crosses 60 % of the width;
  a 600 dpi crop shows the bars present but thin and light where they cross the shaded pane, and a dark slab band
  at 463.9-491.5 pt that Revit draws as a thin line. The bars are therefore not missing or misplaced: at 0.10 mm
  they are lost over the shaded glass at the scorer's 100 dpi, the same thin-stroke limit documented for A105.
  Fixing it means matching the reference's stroke weight over shaded faces, not another hidden-line rule.

- A dedicated railing pen does not pass either. Drawing railing, baluster, railing-rail and top-rail edges with a
  fixed 0.18 mm pen instead of the 0.10 mm projection pen raises recall to A103 96.3 %, A104 97.1 % and A105
  93.1 %, but precision falls to 92.9/89.9/92.6 (tone 3.0/2.9/3.1): the heavier strokes ink strokes the
  reference raster does not resolve at 100 dpi, exactly as the global 1.1x pen sweep did. Reverted. The lower
  balcony bars are present, thin and light over the shaded pane; making them heavier moves both scores in
  opposite directions, so the acceptance rule rejects it.

- The one-to-one panel match needs the nested group blocks flattened first. The final panel edges for view 247014
  are 26 strokes owned by the array's members (`800325`, `800280`, `800340`, `800342`, `800381`, `778316` and
  others) at x -20782..-14463, y 607..1137, i.e. one array outline. The native DXF exposes the panels as two
  INSERTs (`800329`/`800350`) whose blocks are single-panel columns at x -13581..-12271, and the rest of the array
  is nested inside the model-group INSERTs (`800330`/`800331`). Matching our strokes to the 45 lines therefore
  requires expanding the group blocks and applying their transforms; comparing the top-level block extents was
  comparing a single panel with the whole array. The next step is that flattening, not another renderer change.

- Flattening the DXF closes that step with a negative result: the view exports exactly two panel INSERTs
  (`800329`, `800350`), whose blocks flatten to the 45 lines (bbox x -13581.6..-12271.2, y 424.5..1030.4), and no
  top-level group INSERTs `800330`/`800331` exist in the entity list. Our final panel edges are 26 strokes at
  x -20782..-14463, y 607..1137, owned by other array members (`800325`, `800280`, `800340`, `800342`, `800381`,
  `778316`). The two sets do not overlap in x and differ in width (1.3 m against 6.3 m), so the renderer is not
  drawing the same panel instances the reference viewport shows: we print an array outline from the member
  elements, while Revit prints two panel symbols. Matching one-to-one first requires establishing which panel
  instances belong to the A103 viewport and why the other members do not export; the transform arithmetic is
  not the blocker.

- The instance selection is group visibility. A native `FilteredElementCollector(doc, view.Id)` over the thirteen
  `Sunmodule` instances finds all of them present and none explicitly hidden, but only `800329` and `800350` are
  visible in view 247014; the others report `visible=false` with `IsHidden=false` - they are non-exemplar members
  of their groups (`800325` group `800326`, `800340` group `800341`, `778316` group `800213`, ...). Our final
  panel edges are owned by exactly those non-visible members; the two visible instances (`800329` at x
  -48.6..-40.3 ft = -14820..-12280 mm, `800350` at -51.5..-43.2 ft) never appear in our edge set. The mismatch is
  therefore group exemplar selection: Revit draws the exemplar of each placed group and our renderer draws the
  other members. Deriving the rule requires decoding group placement and exemplar choice, not more geometry or
  transforms.

- The section path never applies the group filter. For view 247014 the view plane is at -2182 and `cut=True`, so
  `groupedEquipment` (which requires `!cut`) is false for all fourteen ElectricalEquipment elements; every group
  member, the template `800336` and the symbol `776839` enter the face pipeline with 667 faces each, and HLR then
  keeps whichever copy projects in front. The reader has `SerializedGroupId` and `IsGroupTemplate` but not the
  group's placement helper/anchor, so it cannot tell that Revit places only `800329` and `800350`. The next step
  is decoding the `ElementGroupType.m_placementHelper`/anchor, not touching the renderer yet.

- The group type does not name the exemplar. `ElementGroupType` `800214` (class 1333) reads
  `m_definingGroupInstId=800337` and `m_placementHelper=0`; the `ElementGroup` blocks `800330` and `800351`
  (class 1322) carry no placement helper and an empty `m_gInstRefIds` vector, only geometry (geomSteps, geomTable,
  cellList, pRefFaces). The exemplar link is therefore not in the group type or the group block; it must be the
  member association records (`ElementGroupAssociation`, class 1328), which the reader does not decode for these
  elements. No renderer change until that link is read; the two visible exemplars 800329/800350 cannot be derived
  from the fields at hand.

- Retracted: the A103 panels are selected by the view crop, not by group exemplar order. The collector's visible
  set (`800329`, `800350`) is exactly the set of members whose bounding box intersects the crop rectangle of view
  `247014`: the crop spans x -44.559..71.917 ft in the view plane, `800329` spans x -46.618..-40.257 ft and
  `800350` spans -49.580..-43.218 ft, while every other member ends left of -44.559 ft. The native DXF confirms
  the same edge: its 45 panel lines start at x -13581.6 mm (-44.559 ft), the crop's left edge. The nested-group
  membership decoded earlier is correct as a description of the model, but the "first sub-group member" reading
  was an artifact of this one crop and does not select the exemplar. The decoder must clip at the crop, not at a
  group rule.

- Crop-bounded occlusion does bring the A103 panels back; the earlier "no change" was the broken thin-line
  scorer. The frame appears in the 1200 dpi crop and the surviving 28 edges match the native DXF coordinates
  (for example `(-13581.6,1028.7)-(-12296.5,1028.7)` and `(-12283.2,1030.4)-(-12870.3,858.4)`), with owners
  `800329`/`800350`. The panel block moves 39.26/100 -> 50.37/100 on 405 reference thin-line pixels. It needs
  three things together: the equipment group containers skipped in cut views, exact planar depth plus the
  transparent-face branch on the equipment faces, and a crop-bounded merge. The ablation on the corrected scorer
  (A103/A104/A105):

  | Variant | A103 | A104 | A105 | panel |
  |---|---|---|---|---|
  | baseline | 95.90/93.48 | 96.26/95.55 | 92.55/93.59 | 39.26/100 |
  | group skip only | 95.94/93.49 | 96.21/95.48 | 92.56/93.59 | 39.26 |
  | face crop only | 95.92/93.36 | 96.01/95.55 | 92.47/93.58 | 39.26 |
  | plane + transparency only | 96.03/93.48 | 96.27/95.55 | 92.56/93.59 | 39.26 |
  | face crop + plane + group skip | 96.03/93.32 | 96.28/95.48 | 92.72/93.59 | 50.37 |
  | group skip + equipment merge clip | 96.03/93.43 | 96.21/95.48 | 92.56/93.59 | 50.37 |

  Two prints of the same HEAD differ only by the print date stamp; outside it the page is identical. The
  plane/transparency run changes 210 dark pixels to 160 outside the stamp, so its 0.13 recall change is real
  content, later traced to ConsolidateCoincident (below). The best candidate (group skip + equipment merge clip)
  keeps the panel and gives A103 +0.13 recall for -0.05 precision, but A104 still loses 0.05 recall and 0.07
  precision. Keeping all 43 pre-consolidation equipment edges instead of 28 drops A103 recall to 95.67, so the
  merge is doing useful work. Not committed.



- Narrowing the group skip and adding the cut caps does not make the panel fix precision-neutral. The array-group
  type is identifiable from the file (`ElementGroupType.m_definingGroupInstId` > 0; the group instance reaches it
  through `TypeId`, not `SerializedGroupId`), and skipping only those instances restores the panel (50.37%) but
  A105 falls to 92.06/93.57: in the A105 view the array containers are the drawn representation, so their
  members are not a safe replacement there. A container of array groups can be recognised recursively, but the
  A105 result is the same. Adding the section cut caps as occluders at the plane recovers part of the A103
  precision (93.32 -> 93.44 with walls only) but not A104: the broad group skip still costs A104 0.07 precision
  (96.27/95.48), and the A104 vector diff is only 27 added and 29 removed segments in the Building Section
  details (x 620-1182 pt, y 835-1020), mostly moved detail lines rather than one unrecovered occluder. Caps on
  every category instead cost A104/A105 recall (96.08/92.31). The panel candidate therefore remains A103
  96.03/93.44, A104 96.27/95.48, A105 92.58/93.59; not committed under the recall-without-precision-loss rule.

- Gating the array skip on member visibility restores A105 but not A104. A container is skipped only when one of
  its members' boxes crosses this view's crop rectangle and its section plane; the A105 array containers are then
  kept (no member reaches that crop) and A105 returns to 92.56/93.59. A103 becomes 96.10/93.41 with the panel at
  49.14%, and A104 stays at 96.21/95.47. A104's members pass the same visibility test, so the container is
  skipped there too; the reference's lines are the container's version of the same members, offset by a few
  millimetres (27 added / 29 removed segments). The placement matrices are in fact identical: `800329` holds
  the symbol `776839` at translation (-44.408627, 2.835300, 2.109710) ft and the 37-degree rotation, `800350`
  at (-47.370315, -1.094993, 1.392770), while the containers `800330`/`800351` hold an instance of
  `800329`/`800350` with the identity matrix, and `800331`/`800352` hold their four subgroup instances with
  identity too. The 27/29 segments are therefore edge selection and depth of the nested instance, not a
  transform that can be corrected. A centre-visibility gate with array-only skip gives A103 96.05/93.36,
  A104 96.27/95.56 and A105 92.53/93.58; adding the definition skip gives A103 96.03/93.57, A104 96.21/95.55
  and A105 92.52/93.57. Neither is recall-up-without-precision-loss on all sheets, so the panel fix remains
  uncommitted.

- The nested instance itself is assembled correctly; the container is not a second placement. `--inspect` on
  `800329` and `800330` prints the same 667 face bounds, in the same order, with zero differing lines. The A104
  precision loss was the group/template skip, not the nested expansion. Applying exact planar depth to the
  photovoltaic glass (ElectricalEquipment faces and equipment groups with a transparent face) and skipping
  nothing restores the A103 panel to 50.37%: A103 96.03/93.37, A104 96.27/95.55, A105 92.55/93.59. A103 is
  still 0.11 precision below baseline; the panel block itself is 100% precision, so the residual is lines
  revealed behind the PV panels, not the panel edges. Not committed under the rule.

- The A103 panel and the line pairs lost on A103-A105 had two causes; this supersedes the panel entries above,
  whose array-group, transparency and merge variants were not committed.
  - Sections built no exact occlusion planes for grouped electrical equipment and model groups: both flags
    required a view without a cut, so those sloping faces covered the panel lines by their nearest vertex.
    With the planes in sections too, the panel prints its frame, legs and cell grid. The grid comes from the
    edge set; no surface pattern is needed for it.
  - `ConsolidateCoincident` kept one of two lines within 50 mm even at one depth. No line is nearer there, and
    the survivor came from the unstable depth sort over the whole view, so lines moved when unrelated edges
    changed: on A103, 168 of 1013 merges of lines more than 10 mm apart were such ties. Lines at one depth now
    collapse only when they would print as one stroke. On A104 at x = 918 pt, y 880-915, the reference lines
    with one of ours within 0.3 pt go from 11 to 19 of 20.

  The scorer gives A103 95.91/93.48 -> 96.41/93.20, A104 96.26/95.55 -> 96.37/95.35, A105 92.55/93.59 ->
  92.76/93.55 and the A103 panel block 39.26/100 -> 95.06/100. A001, A101 and A102 are pixel-identical outside the
  print date stamp. With the ink threshold at 220 no figure falls; at 180 only A103 precision does, by 0.11. At
  100 dpi many one-pixel reference lines are lighter than 140 (on A104 at x = 918 pt only 6 of 16 are darker). Not
  every new stroke is right: in a 400 dpi comparison of thin dark strokes, 31 474 of 34 947 new pixels on A103,
  29 615 of 30 172 on A104 and 10 335 of 10 460 on A105 lie within 0.54 pt of a reference stroke.

  The pen was chosen against the reference. With a 1 mm limit instead, pairs a few millimetres apart widen the
  stroke and A104 precision falls to 90.69. An 18 mm limit drops more reference strokes than the pen does.

- Edges that project onto one another could lose their only stroke: the first listed copy stood for them, and a
  face between the copies hid it. The nearest copy stands now (within a millimetre of it, the first listed). That
  made two more rules necessary or possible:
  - A joint between two facets of one saved curved surface inks only where the surface turns away from the viewer.
    The two halves of a saved cylinder (the same radius, origin and axis) are one surface. Pile `512475` is ten flat
    facets on two cylinder faces; the reference draws only its two silhouettes.
  - Where two elements are cut along one line at one depth, the heavier cut pen prints.
  - The stair-only pass that re-ran the edge selection in patterned elevations is removed: its edge selection runs
    only in uncut views, where the first selection already keeps the nearest copy. All six sheets print the same
    vectors without it.

  In a 400 dpi comparison of thin dark strokes, new pixels on a reference stroke number 9 458 on A103, 12 737 on
  A104 and 34 749 on A105, against 6 527, 3 137 and 1 311 off it. The change loses 887, 1 074 and 29 pixels that
  matched the reference and removes 287, 775 and 492 that did not. A001-A102 are unchanged. The scorer gives A103
  96.41/93.20 -> 96.44/93.12, A104 96.37/95.35 -> 96.29/95.14 and A105 92.76/93.55 -> 93.49/93.70. A104 recall
  rises at ink thresholds of 180 (94.41 -> 94.46) and 220 (95.37 -> 95.59). Its drop at 140 includes a stack of
  horizontals 1 mm apart whose merged copy moved by 0.04 pt; the pens on shared geometry did not change. A103
  precision falls at every threshold (92.50 -> 91.82 at 180, 96.66 -> 96.35 at 220). One of the added strokes is
  the edge of a host wall (`1047174`) that belongs to an embedded family document and prints in the project view.
  The midpoint occlusion test also still keeps some long edges that the reference hides.

- The printer now leaves the records outside an exact element table out of every view, as the scene reader, the
  IFC export and the meshes already do. They are the content of loaded families, in the families' own coordinates,
  and records the document no longer holds; only some view modes filtered them. On the sample, 139 such records
  with geometry besides materials reach the views, 137 of them from 33 loaded families. Among them is the host wall
  `1047174`: it printed edges at the origin and covered real linework. On A103 the kitchen table with its bottles,
  the drawer handle and the glass strokes appear, as in the reference. In the 400 dpi comparison A103 gains 3 622
  pixels on reference strokes and 2 789 off them, loses 1 480 on and 3 735 off; A104 gains 26 and 442, loses 166
  and 641; the other sheets do not change. The scorer moves A103 96.45/93.12 -> 96.46/93.07 at ink 140 and
  93.83/96.36 -> 93.93/96.28 at 220, A104 stays within 0.01 at 140. The A105 precision dip at 140 (93.69 -> 93.58)
  is the 1 mm horizontal stack again; at 180 and 220 it does not change. A washing machine still printed behind the
  stippled column, which had lost its right outline; the next step finds the cause.

- With an exact element table, family types are now left out of these views too. A type's geometry is in the
  family's own coordinates, so elevations and sections other than regular fine sections drew it at the model origin;
  on the sample 105 types carry faces, about 96 000 in all. The washing machine behind the column was the type
  `674355`: its face hid the right outline of the round column `414482`. The phantom is gone and the outline is
  back, as in the reference. In the 400 dpi comparison with the previous step A103 gains 3 379 pixels on reference
  strokes and 90 off them, loses 1 514 on and 5 363 off; A105 gains 1 351 and 0, loses 34 and 477; A104 loses 10
  on. At ink 140 the scorer moves A103 96.46/93.07 -> 96.48/93.24, A104 96.29/95.14 -> 96.48/95.15 and A105
  93.49/93.59 -> 93.52/93.71; none of these three falls at 140, 180 or 220. The A101 and A102 page streams differ
  only in the printed time, which alone moves their figures by up to 0.02. The three records of the sample that
  carry an unplaced owner stay; they have not been analysed.

- The solar cells on A103 print as uneven black and white patches where the reference shows even dark cells with
  thin white gaps. A model group record repeats the faces of its members (all 22 such records of the sample, face
  for face, with the same materials) and paints them white, while the panels inside paint their material gray; the
  painter orders near-coplanar faces by their mean depth, which also lets the backing sheet cover cells. Leaving the
  group copies unpainted loses 19 220 matching thin-line pixels on A103, because the white copies hide part of the
  ordering fault, so they stay. A fix needs hidden surface removal between near-coplanar layers.

- Chairs and stools made of small mesh facets vanished from the overview sections: the sliver filter, added to cut
  the file size, drops every one of their facets. Such furniture now prints the joined contour of its saved mesh,
  the projection the fine callouts already use. Dropping the area limit for mesh facets was tried first and
  rejected: the facets become occluders that dot the chair backs and the toilet on A104 and A105, thin-line recall
  falls there, and printing takes four to five times as long with files up to twice as large. Replacing the lines
  of all overview furniture with the contour was rejected too: it rounds the sofa corners on A104 as the reference
  does, but removes real interior lines such as cabinet worktops. In the 400 dpi comparison A103 gains 1 152 pixels
  on reference strokes (the chairs at the table) and A104 1 428 (the bar stool among them), with nothing added off
  them and nothing lost; the other sheets do not change. At ink 140 the scorer moves A103 96.48/93.24 ->
  96.58/93.25 and A104 96.48/95.15 -> 96.51/95.14. The glasses on the A103 table still do not print.

  An upright closed cylindrical furniture support can also contribute its own contour inside the silhouette of
  the whole piece. This follows the placed axis and mesh. Nearer solids of the same furniture and other model
  faces clip the contour. This recovers the metal posts inside the side-table body on A104's Building Section.

- Appliances, light fixtures and the buried water tank printed with the wall cut pen where the section plane crosses
  them. Their categories have no cut style in the file, so there is no cut pen to use; the printer fell back to the
  wall's. They now draw with the projection pen, as the reference does, and a wall cut sharing a line keeps its heavy
  pen. In the 400 dpi comparison A103 gains 10 pixels on reference strokes and loses 237, with 35 removed off them
  and nothing added there; the thin-line mask of the other sheets does not change (it does not see most of a heavy
  stroke getting thinner). At ink 140 the scorer moves A103 96.58/93.25 -> 96.58/93.58.

- An earlier trial projected all three categories whole. The accepted rule applies to specialty equipment and
  furniture systems with projection-only Object Styles and uses the saved face openings. The reference shows the tank's
  front half hiding the fittings behind it, and no shelves inside the refrigerator or parts inside the range hood.
  Without the clip the range hood matches the reference. The tank does not: the joints between the rings of its
  corrugated shell print as horizontal stripes and its wavy sides vanish, because the hidden line pass has neither
  silhouettes of curved surfaces nor a way to tell a smooth joint from a crease. Against the pen change alone, thin
  line precision on A103 at ink 180 fell from 92.15 to 91.40. The dryer's three vents also disappeared in that trial.
  Projecting the saved face opening rims restores all three vents.

- Merging two cut lines at one depth by the cut pen width instead of the projection pen width was tried and rejected:
  it removes a wall edge on A105 that the reference draws.

- The changes were checked on four more Revit 2022 samples, rst_basic, rst_advanced, Technical_school and
  rme_advanced, against `Document.Export` PDFs (`PDFExportOptions`, DPI300) that Revit 2022 made from copies of the
  models: 26 sheets. Revit did not export rme_advanced E102, which we print as a page without viewports. For
  rac_basic the same kind of export measures our print within 1.2 of what the user's reference gives at ink 140 and
  within 0.31 at 220; at 180 the two differ by up to 5.2, so 180 is not used. A Revit page can be 3 pt smaller than
  ours (we use the nominal ISO sheet size) with the same bottom-left corner. The pages have to be aligned there
  first, otherwise the 1189x841 sheets score wrong.

- The other samples are far behind rac_basic with the committed build as well. The framing plans of rst_basic S101
  printed almost empty with it (recall 14 %; 21 % at ink 140 and 43 % at 180 once their view range is read and
  framing is drawn, see the entry on S101 below). Most of the wall section sheet S202 (reinforcement, the wall detail with its
  table, the 3D view) is missing. rme_advanced M601 prints geometry below the view's crop, and E301 prints in black
  what Revit draws in halftone. For the 2021, 2023 and 2024 samples tried, `--list-sheets` reports 0 views on every
  sheet (the committed build says the same for the 2024 rac_basic, whose 2022 file lists 3 to 7 views a sheet).

- Measured 2026-12-02 on the working tree (uncommitted, with the phase and design option rule and the view hiding of
  plans), all 33 sheets of the five 2022 samples against the native Revit export of each sheet; one sheet, rme_advanced
  E102, has no export, so 32 are scored. `tools/parity/score.py` metric, our page placed at the bottom-left of the
  Revit page, mean over sheets, recall / precision in per cent:

  | Sample | Sheets | ink < 140 | ink < 220 |
  |---|---|---|---|
  | rac_basic | 6 | 95.8 / 94.6 | 96.6 / 98.5 |
  | rst_basic | 8 | 38.5 / 71.2 | 42.7 / 73.5 |
  | Technical_school | 2 | 53.9 / 65.8 | 57.1 / 72.7 |
  | rst_advanced | 9 | 58.2 / 96.4 | 39.8 / 96.7 |
  | rme_advanced | 7 | 60.5 / 75.8 | 56.8 / 72.0 |
  | all | 32 | 60.5 / 83.4 | 56.0 / 84.3 |

  Weakest sheets at ink < 140: rst_basic S101 14 / 95, S203 19 / 20, S202 21 / 34, S001 55 / 37, S204 21 / 99,
  S205 16 / 100; Technical_school A1 34 / 41; rme_advanced E201 36 / 44, M100 36 / 87; the graphical column schedules
  of rst_advanced S-2.x 57 to 66 / 99.9 (35 at ink < 180 and 220). The cause is known for S101, S202, S203, S001, M601
  and E301 (above and in the earlier entries) and was not looked into for the schedule sheets. The phase rule
  moved rst_basic S001 from 24.1 / 55.0 to 55.6 / 36.6, S202 from 20.9 / 75.1 to 21.6 / 33.5 and S203 from 12.0 / 54.2
  to 18.9 / 20.4 (recall / precision at ink < 140, pages not aligned): the stand-in draws the whole building where
  Revit shows only the walls or the footing.
  The multi-sample scorer is a script outside the repository; the native exports were made with the Revit 2022 API on
  2026-11-29.

- The framing plans of rst_basic S101 (looked into and changed 2026-12-02). The plan viewports "Level 1" and
  "Level 2" (views 1064656 and 245443) collected one and eight structural columns, no floor sketch, no framing and no
  foundation, and their grids were cut to the extent of those columns, so Level 2 showed grids 2 to 5 and A to C
  where Revit shows all of them. The file holds 472 structural framing records, about 240 of them near the Level 2
  elevation, with geometry in world coordinates, but a framing record names no level (LEVEL_PARAM, reference level
  and the other level parameters are all -1), so a plan can only take it by the view range. The range of these two
  views was in the file all along, as five doubles `0.984 1.969 -3.937 -5.906 0` and the ids `245423, 245423, 311,
  311, -1` (Level 2) and `311, 311, 515270, 515270, -1` (Level 1), but with the ids in pairs, which the scan for
  three equal ids rejected. With the pair shape read, the plan takes the framing by its range, and its outlines
  widen the extent and the grids. Of the 33 sample pages only S101 changes, and byte for byte the others stay as
  they were. S101 against the native export, recall / precision: 14.3 / 95.0 -> 20.8 / 93.5 at ink 140, 22.9 / 95.9
  -> 43.4 / 81.6 at 180, 24.7 / 96.8 -> 50.8 / 87.4 at 220; the mean of the 32 scored sheets 60.5 / 83.4 -> 60.7 / 83.3
  at 140. The follow-up placed the uncropped Level 1 plan from its saved view origin, then projected the three
  slabs from their horizontal top faces. S101 moved from 20.8 / 93.5 to 22.2 / 96.3 at ink 140 and from 50.8 / 87.5
  to 58.2 / 95.1 at ink 220. The school floor-plan sheet moved from 34.4 / 40.9 to 76.0 / 88.6 at ink 140 with
  the same placement rule. The 32-sheet mean at ink 140 moved from 60.8 / 83.4 to 62.4 / 85.4. S101 still needs
  foundations, dimension chains, beam and column graphics, and the Level 2 north arrow.

- Revit reports Wireframe for Level 1 and Hidden Line for Level 2 on S101. Hiding the members of the three floor
  reinforcement systems in Revit removed 1,768 vector strokes from Level 1 and none from Level 2. Medium and
  Fine produce four strokes per bar and Coarse produces one. Drawing the decoded bars raises S101 from
  22.2 / 96.3 to 69.9 / 99.0 at ink 140 and from 58.2 / 95.1 to 84.9 / 96.4 at ink 220. Only S101 changes
  among the 33 sample sheets, and the mean at ink 140 across the 32 with an export rises to 63.9 / 85.5.

- Hiding the foundation elements in Revit isolated 15 cap perimeters and 17 pile circles on Level 1 of S101.
  All use the 0.18 mm projection pen at 1:100. The decoded geometry recovers the same number of perimeters and
  circles. The cap surfaces store a Sand drafting pattern in two materials with distinct colors, including six
  caps that name only their structural material. Printing the foundations and their hatches moves S101 from
  69.9 / 99.0 to 71.8 / 99.0 at ink 140. A separate Revit control assigns the missing perimeter and diagonal wall
  outlines to the lower-level walls and the dense markings inside the caps to other reinforcement.

- The Level 1 wall control on S101 finds four walls cut by the plane and five walls projected from below it.
  All nine are based on a different level. The native export uses 0.35 mm for the cuts and 0.18 mm for the
  projections at 1:100. Its 575 cut hatch strokes match the drafting pattern from the wall type's single
  material. Printing those walls moves S101 from 71.8 / 99.0 to 77.7 / 98.7 at ink 140, from 81.2 / 92.7
  to 84.9 / 92.7 at 180, and from 85.4 / 96.4 to 89.0 / 96.2 at 220.

- Hiding the standalone reinforcement of the central pile cap on S101 removes 11,460 strokes from the native
  PDF. Hiding all standalone bars removes 24,694 strokes. The test exports show centre lines at Coarse detail
  and the two sides of bent bars and their end outlines at Medium and Fine. On the entire sheet, projecting the
  saved shapes raises recall from 77.7 to 80.2 at ink 140, with precision 98.7 in both prints. The other 32
  pages of the five sample models have identical drawing streams, excluding the print timestamp.

- A Fine hidden-line plan projects a framing member below the cut with its saved top polygon when
  the polygon covers the visible body and names a solid projection style. It uses that style’s color
  and pen width at the view scale. This restores the Joist Girder pen on the narrow wing of S101 and
  avoids the small segments from rasterizing the outline on a model-space grid.
  With surface patterns enabled, a supported flange also uses the material’s solid surface foreground
  color inside its saved polygon. The model pen controls the outline, and framing without a solid
  surface pattern keeps its white backing.
  Higher opaque floor faces cover the underlying material fill and preserve any decoded openings.
  A Fine wireframe plan that shows surface patterns takes the same path (S101 Level 1, whose steel beams print
  dark red from the Steel material's solid surface foreground, 0x404080): the beam's top polygon is filled and
  outlined at the 0.1 mm pen, no floor above covers the fill and nothing is masked behind the beam, because a
  wireframe hides nothing. The timber joists, whose material has no solid pattern, keep the outline of the
  generic path. S101 gray error 1.84 to 1.67 and the other 25 sheets of the five samples keep their drawing
  streams. The native Level 1 also inks the two edges of each beam web (0.17 pt apart, inside the flange outline);
  they are not drawn here.
  A Fine hidden-line structural plan that shows hidden lines (`m_showHiddenLinesVal` 1 or 2) draws a framing member
  that lies fully below the cut and under a higher floor face covering its whole top polygon with the Hidden
  Structural Framing Lines style of the model: that category's pen and color, and its line pattern (9 pt dash,
  9 pt gap), each edge starting its own dash. The member is neither filled nor masked behind. On S101 Level 2 the
  joists of Level 1 under the plywood and concrete floors print as dashed double lines instead of continuous
  verticals; S101 gray error 1.67 to 1.62, none of the other 25 compared sheets changes and only one 36 pt block of the
  page gets (slightly) worse. A member that is not wholly under one floor face, a plan of another discipline, hidden lines off
  and a view that hides the category keep the generic path. The dash phase matches the native page to within
  0.4 pt on the joists checked; the hidden steel beams beside the grid lines are dashed here as rectangles and
  differ from the native page in detail.

- A Coarse structural hidden-line plan prints the top outlines of closed, vertically sided
  foundations inside the saved view range. On the entry plan of rst_advanced S-1.0 this restores
  the pile-cap outlines at their saved positions. When the view shows structural hidden lines, a
  supported circular pile fully covered by a cap uses the hidden-foundation graphics style.
  Its saved cap loop supplies the seam for a closed dash and space pattern.

- On S202 and S203 the saved 3D views have inactive crop and section boxes. They isolate a wall and the central
  pile group using view visibility. Projecting the saved cameras and rendering the visible geometry places
  the wall, pile cap and nine piles in their native sheet locations. At ink 140 the full sheets change from
  21.5 / 33.4 to 26.7 / 97.4 on S202 and from 18.9 / 20.4 to 14.3 / 98.0 on S203. S001 also changes,
  from 55.6 / 36.6 to 44.2 / 87.0, and the other 30 pages have identical drawing streams. The S203
  reference uses 40% element transparency on the cap and piles and 80% category transparency for rebar.

- The S203 control with the cap and piles hidden exports the 24 standalone rebar elements as black centre lines
  using the 0.18 mm Rebar projection pen. With the concrete reinstated, the same lines are tinted through the
  front surface. The 80% rebar category setting applies to surfaces. The reader follows the element override
  slots and the category map to recover the saved values. The 40% override and the rebar strokes bring the
  whole S203 sheet from 14.3 / 98.0 to 21.9 / 98.5 at ink 140 and from 21.3 / 97.9 to 32.2 / 98.6 at 180.
  S001 also improves, from 44.2 / 87.0 to 54.9 / 87.9 at 140. The other 31 pages retain their drawing
  streams and raster images, excluding the print timestamp.

- Against `c614e395`, thin lines at 400 dpi over the four samples, a Revit line of any tone counting: 989 thousand
  pixels appear on Revit lines and 359 thousand off them; 384 thousand wrong ones go and 94 thousand real ones are
  lost. Ten sheets move at ink 140. Recall rises most on rst_basic S201 34.11 -> 42.24 and S206 39.54 -> 45.80.
  Precision rises on four: rst_basic S201 87.41 -> 89.14, S203 74.55 -> 86.56 and S206 80.23 -> 86.05, and
  rme_advanced E101 73.78 -> 74.67. It falls on six: rst_basic S001 85.75 -> 82.15 and S202 82.59 -> 75.32,
  rme_advanced E301 53.92 -> 51.53 and M601 80.87 -> 80.11, rst_advanced S-1.0 70.98 -> 70.01 and
  Technical_school A2 89.73 -> 89.51.

- Printing the nearest of coincident edges, alone, adds 775 thousand pixels on Revit lines and 291 thousand off them
  over these four samples and rac_basic, and loses 8 thousand real ones. It stays, but on rst_basic S202 it adds
  three wrong pixels for each real one and on rme_advanced M601 two: the farther copy was often hidden, and the
  nearer one shows what visibility still gets wrong. On S202 two lines appear inside the cut wall. On E301 a bell of
  mesh lines appeared around each pendant light, where Revit draws a stem and a disk (the next entry).

- The bell was the light distribution mesh of the lighting fixtures: a polygon mesh node whose graphics style belongs
  to the Light Source subcategory (-2001121). The Revit 2022 API returns the same mesh with that style, and the three
  views of E301 hide the subcategory, as do all 140 views of rme_advanced where Revit lets it be hidden. The parser
  dropped the style of the node, so the print could not apply the view setting, and the mesh also hid the lamp stem.
  A mesh face keeps the style as `PolyMeshStyle`, apart from `GeometryStyle`, which the mesh and IFC exports read, so
  those still contain the mesh (whether Revit's IFC export does was not checked). Elevations, sections and shaded 3D
  viewports skip a mesh whose subcategory the view hides.

  Over the five samples the print changes on rac_basic page 6 and rme_advanced E101, E301 and M601. Thin lines at
  400 dpi against Revit, any tone, print time stamp excluded: E301 adds 2086 real and 397 wrong pixels, drops 22 799
  wrong and 7822 real ones; E101 drops 6018 wrong and 197 real and adds 558 wrong; M601 drops 1884 wrong and 238
  real. In the lost clusters that were looked at, the real pixels were pieces of bell lines lying on a heavy Revit
  stroke. At ink 140 precision moves E101 74.67 -> 74.74, E301 51.51 -> 51.72 and M601 80.11 -> 80.16, and E301
  recall 66.69 -> 66.60.

  Still open. The top of the pendant is not printed. The placeholder isometric of a 3D view (on a rme_advanced sheet,
  only M601) is built without the view, so it applies no visibility setting and still holds these meshes. The
  planting, entourage and site passes, the furniture mesh silhouette pass and the plan printer do not apply the
  filter; in the five samples no mesh of their categories has a graphics style. The file is read as hiding Light
  Source in 121 of the rme_advanced views for which hidden categories are read, fewer than the 140 Revit reports.
  The views of the rac_basic and rme_advanced sheets that printed with their view drew no such mesh.

- rac_basic page 6 changes for another reason. Two edges at one depth closer than the pen collapse into one (on A105
  a curtain panel edge and a mullion edge 5.5 mm apart), and the one that stays follows the order the unstable depth
  sorts leave, which depends on unrelated faces. Without the lamp faces the print keeps the panel edge and loses a
  mullion stroke the reference inks. With depth sorts that keep the input order, the filter changes no pixel of that
  sheet, but they keep the panel edge too and A105 recall at ink 140 is 93.29 against 93.38, so they are not in the
  code. The scores of the page against the reference stay at 93.38/93.57 (ink 140). The next entry supersedes this.

- Which lines print now follows from the set of edges, not from the order they were collected in. One order on an
  edge's own properties (the longer line first, then the cut one, then coordinates, depth, category, styles, faces and
  plane) breaks every tie in the edge depth sorts, in `MergeOverlaps` and in `ConsolidateCoincident`. Stable sorts
  alone would not do: the later regroup passes and a third line could still reorder a pair. Faces, context shapes,
  levels and grids are sorted stably, so their ties keep element order. With the edge lists shuffled by two seeds
  before the edge sort, before occlusion, before the merge and before the consolidation, all 33 pages of the five
  samples print the same vector paths. That run did not shuffle the face, level and grid lists; unit tests cover them.
  In a comparison of stroked straight lines, the new order loses no line of rac_basic at a tolerance of one pen
  (0.29 pt). One line of rst_basic S206 moves by less than 0.35 pt, 25 pt of line on an rme_advanced page by less
  than 0.6 pt, and Technical_school differs in a few fragments under 1 pt. rst_advanced has no difference beyond a
  pen.

- `MergeOverlaps` also signed a line's offset by the edge's own direction after folding its angle into half a turn.
  Parallel lines running opposite ways on both sides of the model origin fell into one group and could merge, so one
  of them disappeared (both jambs of a wall centred on the origin), and opposed spans of one line never merged. Both
  terms come from one direction now.

  This costs one stroke that the reference draws, on rac_basic page 6: a curtain mullion edge 40 mm from a column
  edge that is 26 mm nearer. Its pieces run both ways, so they were never joined, and pieces of 3000 and 2700 mm were
  too short to count as copies of the 6000 mm column edge. Joined, it is 5700 mm long, and `ConsolidateCoincident`
  keeps only the nearer of two such lines within 50 mm. The same mullion would have been dropped before if its pieces
  had run one way. A later entry below changes that rule for lines at different depths.

  The two changes together do not bring the print closer to the reference by pixels. Against the previous step, thin
  lines at 400 dpi over the five samples, a Revit line of any tone counting: 3 611 pixels appear on Revit lines and
  320 off them, 3 997 on them and 57 off them disappear. The largest loss, 2 325 on S206, is the line that moved by
  about a pen. At ink 140 recall moves S206 45.79 -> 45.68 and rac_basic page 6 93.38 -> 93.25 (unchanged at 220);
  precision moves rac_basic page 4 93.51 -> 93.62 and rst_advanced S-1.0 70.00 -> 69.72, where nine verticals moved
  by about 0.2 pt.

- Using the pen rule at every depth, so that two lines that print apart both stay, was first measured on the five
  samples in a trial build. In every view it adds 14 640 pt of stroked straight lines and removes none (one-pen
  tolerance). On rst_basic S001, S202 and S203 all it adds comes from the isometric massing that stands in for a 3D
  view, where it doubles long diagonals. Reading these as lines the reference leaves out went too far: the next
  entries show that this stand-in cannot be compared with the reference. With it left on the current rule, it adds
  12 574 pt on rac_basic pages 4-6, Technical_school A2 and rst_advanced S-1.0, 73 % of it on a Revit line within
  0.54 pt. Beside an old stroke that is on a Revit line, 8 846 pt of the new ones are on one and 2 091 pt are not;
  beside an old stroke that is off, 283 pt are on and 1 344 pt are not. The mullion edge on page 6 returns, and the
  windows on page 5 get the third frame the reference draws. The cost shows on page 4: in a narrow strip where the
  reference draws nothing and we already draw two lines, the added ones merge into a black bar.

  For that second variant, thin lines at 400 dpi, any tone, give 77 265 new pixels on Revit lines and 25 654 off
  them. The 1 822 and 426 counted as vanished are not removed strokes, as the vectors show none. The scores barely
  move: over the five changed pages recall/precision change on average by +0.09/-0.09 at ink 140 and -0.05/+0.03 at
  220; the largest falls are precision -0.36 on page 4 at 140 and recall -0.16 on page 5 at 220. With the rule in
  every view the mean precision falls by 0.69 at 140, down to -2.56 on S203.

  The code now has that second variant. All 33 pages have the same vector paths as in the trial build, and two runs
  with shuffled edge lists print the same paths again. A separate rule that kept both profile edges of a railing in
  an elevation when they were farther apart than the pen is gone, since the general rule covers it. The one
  difference is edges closer than a millimetre under a stroke narrower than that (a 0.1 mm pen at scales finer than
  1:10), which now merge. Two older limits remain. A single view printed outside a sheet measures the stroke at
  1:100, while its page picks the pen at the draw scale. The separation of two sloping lines is read between their
  end coordinates, not square to them, so sloping lines offset along one axis can merge although they print apart.

- That sloping-line limit was measured on the five samples with a trial switch that takes the separation square to
  the kept line; it is not in the code. In every view it adds five sloping pieces, 2 067 pt, on rst_basic S001, S202
  and S203, 0.75-2.58 pt from the stroke that is kept now. With the isometric stand-in left out it adds none, so all
  five come from the stand-in. On S001 and S203, rendered whole, no model can be recognised where the reference has
  its 3D views; there are long diagonals, one running past the sheet frame. The five lie on no reference line, which
  says nothing about them. In the other direction 73 stroke paths leave rac_basic pages 4-5 and Technical_school A2
  and one appears. Only 33 pt, in nine pieces, are left with no stroke within a pen, and all of it lies on reference
  lines (400 dpi, 0.54 pt). Recall and precision of the pages with those removals move by 0.09 or less.
  rst_advanced and rme_advanced do not change. No test pins either formula: the net10.0 suite passes with the switch
  on.

- Why the isometric stand-in shows only diagonals on rst_basic, measured with trial switches that are not in the
  code. The geometry is complete: with line hiding switched off and the mass categories left out, the stand-in shows
  the building with its roof frames, floors and piles. When measured, before the change in the next entry, hiding
  kept 55 of 18 498 edges. Three things add up. Conceptual masses (categories Mass and Mass Form) were collected and
  wrapped the building (the placed mass still is); the stand-in
  is built without the view, so no visibility setting hides them, and the reference shows none on S001 and S203.
  Asked later through its API, Revit 2022 lists no mass element as visible in any sheet view of the five samples that
  it can list elements for, including "Structure (Complete)", which does not hide the Mass category. A
  face counts as nearer by its nearest corner; in isometry the faces are oblique, so a long face hides what stands in
  front of its far end. An edge is judged by its midpoint alone, so a thin part crossing there removes the whole edge.
  Edges left after hiding: 59 without Mass Form only, 311 without both mass categories, 2 046 with each flat face's
  own depth at the midpoint (openings make no difference to the printed paths), 4 570 with those two together. Cutting
  edges into pieces of at most 150 mm as well leaves 20 454 pieces of 104 568; cutting alone leaves 436. Even with all
  three the sloping roof rafters are missing, for a reason not yet traced, so these trial switches are not a fix. The
  stand-in also keeps its own camera and applies no view crop, so "Central Pile - 3D" would show the whole building
  even with correct hiding. In history, the S001 viewports still show the building at 5bd1cbe2, which compared the
  farthest corner, and only the diagonals at the next commit, e91cf4ce, which moved to the nearest corner and also
  began to count a midpoint on a face boundary as inside. It was measured on rac_basic elevations A103-A105.

- The same masses also broke ordinary elevations and sections. On rst_basic S206 the South and West elevations
  printed the outline of a mass where the reference draws the roof purlins, posts and gable frame. Two things kept it
  there. The file lists Mass among the hidden categories of these views, but the elevation printer dropped elements by
  that list only in regular fine sections and in details with painted cuts. And the mass family's own forms (category
  Mass Form, which none of the lists read holds) were collected as if placed, although the family record owns them.
  The list now holds in every elevation and section viewport on a sheet (printing one view on its own still passes no
  view to the printer), and with an exact element table the family-owned records of both
  mass categories are left out. On S206 the list alone mostly removes strokes; the structure appears when both apply.
  Leaving out every category's family-owned records in every view was tried and not taken: some of them have faces
  that no placed instance repeats (a roof profile in Technical_school, a blend in rme_advanced, six records in
  rac_basic).

  Checked with a read-only query in Revit 2022 on copies of the five samples. The 32 elevations, sections and details
  placed on their sheets all have a saved list here, and each agrees with Revit on every category Revit lets be
  hidden: nothing hidden that Revit shows and nothing missing. Of all 71 views placed on sheets, 48 have a list
  here and agree in the same way; of the other 23 (legends, drafting views, renderings, schedules and one 3D view)
  Revit hides Mass only in the 3D view. Revit lists only family instances as mass elements, none of the forms a
  family owns. A first version of this change kept listed parts in see-through views, because hiding them removed
  765 pt of S206 strokes that the reference draws. The view's own settings speak against that: both S206 elevations
  are set to show originals only and hide the Parts category, and Revit lists no part in them. What inks those lines
  is taken up two entries below.

  In the five samples 11 pages change and rst_advanced does not. At ink 140, recall/precision move from 45.68/86.00
  to 79.20/92.47 on rst_basic S206 and from 42.24/89.13 to 74.34/89.08 on S201; Technical_school A2 goes from
  72.83/89.45 to 72.95/90.85 and rac_basic hardly moves. It is not a gain everywhere. On rme_advanced E101 recall
  rises 69.16 -> 72.78 and precision falls 74.74 -> 72.55: where the page was blank, walls and a door now print away
  from the reference's, a separate error the mass covered. On the pages with a stand-in (rst_basic S001 and S203,
  rme_advanced M601) precision falls by up to 3.5 points at ink 140 and 4.2 at ink 220, since more of a model seen by
  another camera prints. rst_basic S202 loses 0.9 points of recall and gains 15.6 of precision at ink 140; the 695 pt
  of its removed strokes that lie on reference ink belong to a beam the reference does not draw, lying on a hatch.
  The cross braces of the S206 South elevation were still missing then; the next entry traces them, and a later one
  prints them.

- Why the S206 South cross braces are missing, traced edge by edge; the trial switches are not in the code. The
  braces are 30 mm rods (Structural Framing) that slope in depth as well as across the view. Their faces are collected
  and painted, 64 sloped edges of 16 rods reach line hiding, and none survives it. Two rules of `OccludeEdges` do
  this together. A face counts at its nearest corner, so a face of a sloping rod stands in front of the rod's own
  edges and of the braces beside it. An edge follows its midpoint alone, so a louvre crossing the midpoint removes the
  whole edge, although the reference shows the brace in every gap between the louvres. A reimplementation of the
  rules, compared with the reference's strokes along the same edge lines, keeps none of that ink with both rules as
  they are, 42 % (precision 76 %) with each face at its own plane depth, and 96 % (precision 100 %) when every piece
  of an edge is also judged by itself. In the real pipeline, applying the latter to the brace edges only, the printed
  strokes go from 30 % of that ink (louvre strokes crossing the lines) to 91 %, and the braces stand where the
  reference draws them; recall of S206 rises by 0.47 at ink 140. These are the first two of the three causes found for
  the isometric stand-in. The rules served every elevation and section; changing them for all was measured later (the
  entry on cutting edges into visible stretches).

- The strokes that `DPart` geometry fell on are the outlines of the divided parts themselves. The reference inks a
  closed rectangle for each 1.5 m piece of the S206 South elevation's near wall, 10 mm apart, and their sides agree
  with the parts' extents within 0.02 pt, down to a 39 mm sliver at the end. The two `CL_W1` walls underneath are plain
  six-face boxes here, and their material has only a drafting stipple (Sand - Dense). Against that stand the saved
  `VIEW_PARTS_VISIBILITY` of 1 (originals only), the Parts category in the hidden list, and Revit's own answer: no
  part in the view. In rst_basic the only view where Revit lists parts is a 3D view that shows them. Which element
  Revit inks there is not established. It needs an export from a copy with the parts, and separately the walls,
  removed inside a transaction that is rolled back.

- One more line missing from that S206 elevation, at x 268 pt, is not a part line: it is the near edge of a side
  `CL_W1` wall. A flat wall 280 mm nearer covers the edge's midpoint, so the whole edge goes, although the reference
  inks the pieces above and below that wall. Here the depths are right and the midpoint rule alone is at fault: judging
  that wall's edges piece by piece prints both pieces within 0.1 pt of the reference's. Cutting edges into visible
  stretches (the entry after the next one) now prints both.

- Far clipping on elevations and sections, measured on the five samples. The rule first tried clipped by the stored
  mode alone, with the far side's flag standing in for mode -1; a later measurement (below) showed that Revit also clips
  the views that store mode 0 with the far side active. With the first rule in the code, only pages with a clipped
  viewport change: rst_basic S001, S201, S202, S203 and S206, Technical_school A2, and rme_advanced E101, E301 and
  M601; rac_basic and rst_advanced do not. At ink 140 precision falls on none of the nine and rises by 1.5 points on
  average (S206 92.47 -> 95.10, M601 79.68 -> 85.76); mean recall moves by +0.03, up on one page and down on five,
  E301 the most (66.60 -> 65.83). At ink 220 mean recall rises by 1.54 and precision by 1.08. E301's jump there from
  55.23 to 64.84 is the metric, as an earlier trial with the same E301 scores showed: faces beyond the bound filled
  much of Section 18 gray, the line metric cannot see a line inside such a fill, and 27392 of the 27393 newly matched
  reference line pixels lie beside it. Parts of the largest clusters of matches lost on S206, M601, E301 and A2 were
  examined, not all of them. On S206 solid strokes beyond the plane had lain on the reference's dashed level line. On
  M601 and A2 they had run a point or two beside a heavy reference stroke, with our own stroke for it still there.
  On E301 they had also crossed its hatches and gray fills. The square duct sections that the reference fills gray on
  E301 then printed white, their gray having come from geometry beyond the plane; Medium and Fine sections have since
  filled the duct ends themselves. No sample has an opening, a windowed detail
  or a round shaft across a far plane, and no sample view clips with a line; unit tests cover those paths.
  Measured later with the compensated gray error at 100 dpi, the far side's flag also decides for a stored mode 0: a
  detail section no longer prints the parapet and cornice at the far end of a long building above its roof, one detail
  page falls from 0.84 to 0.81 and one structural sheet from 0.69 to 0.65, the mean from 0.552 to 0.549, and no page rises.

- Curtain walls in a plan, measured with the same error. A floor plan of a building with a curtain wall on each
  side printed the heavy 0.709 pt footprint of 22 of its curtain walls over the thin mullion and glazing lines of the
  reference, because the plan resolved a wall from its cut panels only when their saved order was read, every cut
  covered it from end to end, and the solid of each pane was flagged closed. 11 of the 22 walls have a wall root the
  reader does not decode to its end (the four examined stop at a geometry step of a class version it does not list),
  so no panel order was stored: the panels the file hosts on the wall equal the stored order on all 12 walls where
  both exist, and now stand for it. The corner posts are wider than a thin wall, so they were left out of the cover and the first span began
  150 mm in; the cover now takes a post by the centre of its cut, lets one wall thickness at each end belong to the
  join with the next wall, counts the cuts of all curtain hosts there (the next wall's corner post covers the end
  of this one), and counts a door hosted on the wall for the cell it stands in (the walls with gaps of 1830 mm in
  their cuts are the ones with a door panel).
  Two panes of a long wall had a closed prism of six faces that the reader flagged open, because its corners agree
  bit for bit only before the placement transform; the plan now takes a pane whose edges pair to a micron of a foot.
  The page falls from 0.70 to 0.47 and the mean from 0.549 to 0.541; no other page changes. One wall of 22 still
  prints the fallback: none of its panels crosses the cut plane.

- Detail lines drawn on a sheet, measured with the same error. Three sheets of the electrical and mechanical model
  carry lines of the sheet itself: the riser wires of a power diagram (60 lines of a custom style of pen 6, three arcs of
  pen 5), the dividers of a duct sheet (two lines of that style) and the column rules of a legend (four lines of pen 3).
  They printed with the annotation pens (pen 3 is 0.25 mm, pen 5 is 0.5 mm, pen 6 is 0.7 mm) and butt caps. Matching
  the strokes of the reference at the same end points shows 0.35, 1.0 and 1.4 mm with round caps: the model pen
  row of the finest scale, as a drafting view at 1:1 prints (the file stores rows from 1:10, and 1:10 is the nearest to a
  sheet). The title-block lines on the same pages already agreed. The power diagram falls from 0.69 to 0.49, the duct
  sheet from 0.69 to 0.45 and the legend from 0.35 to 0.27, the mean from 0.541 to 0.521, and no other page changes.

- A slab edge against its floor. A detail at grade carries a floor 100 mm thick and a haunched slab edge under it; their
  cuts touch along 600 mm of the floor's underside, and each cut drew its own 0.7 mm line there. The reference draws
  the outline of the two as one slab: the span is absent, and the floor's underside stays only where nothing hangs
  from it. The chords of a floor and of a slab edge on one line with opposite face normals now cancel over their common
  span, and nothing else does (two floors that touch keep both lines). The section sheet of that model falls from 0.80
  to 0.79 and no other page changes. Round caps on every stroke were measured in the same round, since the reference
  draws all of its strokes with them: the mean moves from 0.521 to 0.519 but one page gets worse (0.82 to 0.84), so the
  strokes stay as they were.

- A beam's lower edge twice. The sheet export of the reference holds two identical lines for the lower edge of each
  beam of an elevation and one for the upper edge, and the PDF repeats them: the doubled stroke prints darker, since
  anti-aliased strokes add up. The collapse of coincident edges took the second line for a duplicate, as it does for
  a railing board drawn four times, so those bands were pale in ours. Projected structural framing edges that coincide
  within a millimetre now stay as two lines; farther apart they still collapse when they print as one stroke (the
  jambs of two members 8 mm apart at 1:100), and cut edges and every other category keep the old rule. Collapsing
  no framing edge at all took the elevation page 0.01 lower still, but it also drew those jambs twice. The page falls
  from 0.86 to 0.79, the mean from 0.520 to 0.517, and no other page moves.

- A slab cut across its opening. In a structural section at 1:200 the reference cuts each floor only in the bays where
  the slab stands: three stretches of a few metres, with the back edge of the opening drawn thin between them. We cut
  the whole width with the heavy pen, because the stop at openings was kept to Fine sections (detail level 3) and this
  section is Coarse. The opening is part of the floor's geometry, so the gate is now the verification alone (an opaque
  view, closed opening faces, a cut that the remaining faces explain) at every detail level. The page falls from 0.65
  to 0.57 and the mean from 0.517 to 0.514, and the 25 other pages do not change apart from the print date. Left
  unfixed on the same page: the small mark inside the cut of a beam, the filled section arrow and the dimension strings
  of the plan.

- Services behind a partition. In a Fine electrical section the reference draws a flexible duct, a diffuser and the
  light fixtures above a ceiling in full, although a partition stands between them and the cut plane. We painted that
  partition's face white over everything farther than it, so the half of the duct behind the partition and the fixture
  vanished, and the same face hid their edges (a second path clipped the fixture's edges against every planar face of
  the context). The rule that the context does not hide a service existed for mechanical equipment alone, read from a
  Coarse view. The view's discipline is electrical, and the reference shows the services of every discipline there,
  so a shaded electrical view now paints ducts, flexible ducts, terminals, accessories, pipes, fittings, equipment,
  fixtures and lighting devices over the context and keeps its faces out of their edge tests. The page falls from
  0.880 to 0.852, a second electrical page from 0.488 to 0.486 and the mean from 0.514 to 0.513; the 24 other pages
  do not change apart from the print date. The reference prints these views as an image with gradient shading where
  we fill flat grey, which bounds the gain. Left unfixed on the same page: the roof fan's housing (ribbed louvres
  against a smooth dome in the reference), the outline of the terminal flange at the foot of the duct, and the
  segmented outline of the flexible duct.

- Cutting edges into visible stretches, measured on the five samples against the build with far clipping. Pixels
  that a variant adds or drops are counted on the reference's strokes and off them; "net" is added minus dropped
  over all pages. Two changes were tried: reading a flat face on its plane, and judging an edge stretch by stretch.
  Used in every view, the two together added 3.06 million pixels off the reference, 85% of them on the pages with
  the isometric stand-in (S001, S203, M601), and mean precision at ink 140 fell by 10.4 points, so the stand-in
  was left on the midpoint rule then (that comparison used the wrong isometric basis; the next entry repeats it
  and records the later change). Outside it,
  the plane alone gains a net 219k pixels on the reference and 55k off it, the stretches alone 8k and -34k, both
  together 295k and 23k. Along the S206 braces the print covers 30.3% of the reference's ink before, 60% with the
  plane alone, 24% with the stretches alone and 90.9% with both. Using both in elevations only gains 66k and -2k, in
  structural framing only 147k and -6k. Keeping the midpoint rule for the edges of tessellated surfaces other than
  framing gains 271k and -9k, and that scope is the one in the code.

  As implemented the net is 264k on the reference and -7k off it. Twelve pages change: rac_basic A103-A105,
  rst_basic S001, S201, S202 and S206, Technical_school A2, rst_advanced S-1.0, and rme_advanced E101, E301 and
  M601. Over them mean recall and precision rise by 0.85 and 0.12 points at ink 140 (recall up on ten pages and down
  on two, precision up on seven and down on five) and by 0.18 and 0.02 at ink 220. The largest gains at ink 140 are
  recall on S202 (16.77 -> 20.01), S201 (74.34 -> 77.56) and S206 (80.29 -> 82.99); the largest precision loss is
  S001 (79.89 -> 79.29). The x 268 pt line of S206 prints in both pieces. The S206 braces stand where the reference
  draws them, though some print as one line where it draws both edges of the rod, and a few pieces stop short of the
  louvres.

  It also prints lines the reference does not have. The longest one examined, on rac_basic A103, is the bottom edge
  of an 11 m wall that runs at an angle to the view. At its middle another face of that wall and a pad face lie
  35 cm behind it, but their nearest corners are 4 m in front, so the older rule hid the whole edge. Read on their
  planes they hide nothing. Strips 4 mm high of other elements, which do stand in front, take 2.6 m there, and
  3.8 m beyond them print. Line hiding finds no face in front of that part, and what hides it in the reference was
  not looked into. On Technical_school
  A2 the reverse limit stays: a 1.27 m curtain panel over the middle of edges about 32 m long takes them whole, as
  before, because a see-through face keeps the older rule. Reading it on its plane was tried: it did not bring back
  what the trial with both changes had there, and on rac_basic A103 it added 522 pixels on the reference and 1278
  off it. Printing all sheets of the five samples took 5-8% longer in total over two single paired runs, while the
  same baseline build varied by up to 23% on one sample between them. Skipping faces that lie nowhere in front of
  an edge showed no gain beyond that noise.

- The isometric basis was wrong, a cause not found by the entry on why the stand-in shows only diagonals. Beside a
  right of (0.707, -0.707, 0) and a view direction of (0.577, 0.577, -0.577), the up vector (-0.408, -0.408, 0.816)
  was not square to that direction (dot product -0.94). The sheet therefore projected along (1, 1, 1) and showed the
  model from below, while depth was measured from above. For a point at height y on the sheet and distance t along
  the projection line the depth was -0.94 y + 0.33 t, so a face counted at its nearest corner counted mostly by how
  high it reached on the sheet. The up vector is now (0.408, 0.408, 0.816). In the five samples only the pages with a
  stand-in change: rst_basic S001, S202 and S203 and rme_advanced M601. Over them mean precision falls by 3.1 points
  at ink 140 and recall rises by 0.1 (S001 20.54/79.29 -> 20.84/75.87, S202 20.05/92.14 -> 20.12/89.99, S203
  10.51/83.05 -> 10.33/79.09, M601 52.80/85.75 -> 53.04/82.84). These figures cannot judge the stand-in: with its own
  camera, scale and visibility, its lines do not lie where the reference draws the same parts. By eye the flat round
  roof on M601 now lies on top of its outline, and rst_basic still prints little more than long diagonals.

  On the corrected basis the line-hiding rules of the entry above were tried on the stand-in again, with a trial
  switch. On S001 the left retaining wall with its footing and panel joints and the end wall with the sloping top
  appear, laid out as in the reference and not mirrored. On M601 a whole building appears, with its floors and
  rooftop equipment. Large faces still hide most of the rst_basic structure. Over the four pages the trial adds a net
  99k pixels on the reference and 1.02 million off it, and mean precision falls by a further 16.9 points at ink 140
  while recall rises by 1.5. The stand-in has hidden lines by these rules since then, because by eye it shows far
  more of the model and the figures cannot judge it. With the rules in the code, all pages of the five samples print
  as in the trial. The stand-in also draws level lines across itself, as an elevation does; that is unchanged.

- Moving the A102 stair mask from the last nose below the cut to the cut plane is still a loss under the corrected
  scorer: A102 94.09/96.84 -> 94.02/96.78. The stored tread line is the one the reference inks; reverted.

- The sampled A104/A105 residual bands are stroke width, not geometry. Side-by-side 600 dpi crops of the A105
  stair section (x 648 pt, y 705-835) and the A104 wall detail (x 705 pt, y 849-993) show the same lines at the
  same places; the reference's raster strokes are two dark pixels wide at 100 dpi and ours are one antialiased
  pixel. This covers those bands only; other blocks were not re-attributed after the scorer fix.

- The frontmost-copy rule for the A103 rails is the sum of parts that were each measured. Selecting the frontmost
  copy is the echo pass already in the code (nearest of the copies that project within a millimetre, A103
  95.9/93.5%). Clipping each rail only by faces in front of that copy gives A103 96.4/92.6%, A104 96.6/93.7%,
  A105 92.8/93.0% — the bars print, but three sheets lose precision. Adding the "drop rails whose midpoint is
  inside a solid rail" test changes nothing at all (identical numbers): with the shells of `566588`/`566589`
  (29 closed solids, 379 triangles) no clipped rail span has its midpoint inside a shell, because the bars are
  separate boxes rather than rails buried in mass. The precision loss on A104 is not the solid test's to remove;
  it is the bars that sit beside the solid mid-rail and that the reference omits. Combining the three steps
  therefore reproduces the earlier measurement, and the rule is not committed.

- A103's largest 200 dpi gaps are the louvered low structure at the bottom left (page 331–374 × 1066–1080 pt,
  recall 0–6%). At 600 dpi the reference draws fine horizontal slats with diagonal ties and a stepped outline;
  our print draws the same polygons flat white with no texture. The face belongs to the floor
  `512683 "Timber Suspended Floor"`; its face material `185148` decodes no pattern at all, while the compound
  layer material `713090 "Interior finish"` carries drafting surface pattern 429 (twelve dashed segments at
  2.0 mm). Two fixes were tried: allowing the drafting surface patterns at any scale instead of only fine
  sections, and extending the dashed-pattern branch from walls to floors. Neither changed A103 (95.9/93.5%) —
  A105 even lost 0.1 — because the visible face resolves to the pattern-less material. The reference's slats are
  therefore a rendered texture of the floor assembly that the decoded face materials do not carry.

- Binding the floor layer's pattern to the face is moot: the louvered block is not a floor. In the section basis
  (view 247014, H = X, V = Z) the block's model box is x −14.5…−12.7 m, z 0.9…1.2 m, and the elements there are
  the solar-panel array `800325` `SunModule SW 245 Silver Mono - 10 Deg. Angle` (667 faces) with its instance
  group `800331` (2668 faces), plus terrain. The floor `512683` comes from a different view and area. The
  reference's slats are the panel frames and mounting rails; binding pattern 429 to a floor edge would have hit
  nothing, which is why the attempt printed byte-identical sheets. Drawing the panels' rails is the actual next
  lead for this block.

- Keeping the panel edges does not help either. The panels' faces do reach the face list (5237 faces of
  `800325`/`800331` are added with `outline = True`, `fineFace = True`, projected areas 180–13 000 mm²), so their
  edges enter the pipeline and are then absorbed by `ConsolidateCoincident`, whose 50 mm tolerance merges the
  rails that sit a few millimetres apart on paper. Exempting `OST_ElectricalEquipment` from that consolidation
  inks every rail but costs the sheet: A103 recall 95.9% → 95.4%, tone correlation 0.97 → 0.96 and MAE 3.0 →
  3.1, while A104 and A105 stay put. The reference draws a subset of the rails (its hidden-line selection), so
  the consolidated outline is closer to the score than the full edge set. Reverted.

- The 200 dpi scan of A104 and A102 attributes their largest blocks to the metric, not to missing geometry. On
  A104 the worst blocks (0 % recall at page 907,389 and 1238,389 pt) contain four vertical board lines; a 1200 dpi
  run-length across them gives 0.085 mm for the reference and 0.106 mm for us, so the widths agree, and a 500 dpi
  crop of the same area with the same 0.5 mm tolerance finds nothing missing. What differs is the pixel value at
  200 dpi: the reference page carries its linework as an embedded raster that is already dark, while our thinner
  vector lines antialias above the 140 threshold on that grid. The two pages also differ slightly in size — the
  reference is 839.98 × 593.98 mm against our 841 × 594 mm — but both rasterise at 7.87 px/mm, so the content does
  not drift. On A102 the largest persistent block (690–780 × 790–850 pt) is a fixture's curved symbolic profile
  (a basin outline) that we do not draw; the room's stipple fill around it matches. Symbolic family curves remain
  outside the decoded subset.

- Re-baselining at the reference's own raster resolution invalidates the high-dpi recall figure. The reference
  pages carry their drawing as 81 tiles of 1063 × 876 px over 238 × 210 pt, i.e. a 321 dpi raster. Scoring at
  320 dpi with the 0.5 mm radius gives precision 96.4–99.8 % on every page but recall 99.0/27.7/97.8/40.4/12.9/99.2 %
  — pages A101, A103 and A104 collapse while A001, A102 and A105 stay at 98–99 %. The cause is the scorer's
  stroke extraction: `line_ink` keeps pixels that survive a 3 × 3 erosion, and our 0.1 mm vector lines are 1.3 px
  at 320 dpi, so erosion removes them, while the reference's raster lines (0.085 mm drawn, ~2 px of antialiased
  dark) survive. Our precision stays high because what little ink we produce lies on the reference's strokes. The
  100 dpi grid, where both sides alias to the same pixel scale, remains the only fair comparison; higher-dpi
  recall measures line width, not missing geometry.

- The A102 block is a door's swing, not a fixture curve. The crop at 690–780 × 790–850 pt shows door 106A: the
  reference draws the leaf and a double fan of swing arcs, our plan draws only the opening. Instrumenting
  `CollectLevel` shows the Level 1 plan (level 311, view 312) has no open door gaps but three saved door plan
  symbols, with 5, 5 and 9 curves and 1, 1 and 2 arcs; the third (a double door) carries the arcs the block
  needs. The symbols are selected and `DrawDoorPlanSymbol` is called for all three, so the swing is lost inside
  that drawing routine — it maps each arc through the symbol matrix and calls `page.DrawArc` with
  `angle ± curve.T0/T1`. Checking that angle convention against the stored arc spans is the next step, not a new
  decode path.

- The swing convention is correct; the missing swing belongs to a generated plan. Instrumenting
  `DrawDoorPlanSymbol` shows thirteen arcs drawn with sane geometry (radius 2.36–2.84 ft, angles −94…−270°), and a
  side-by-side crop of the upper A102 plan shows the Bath and Laundry doors with the same double fan the
  reference draws. The `106A` door sits on the deck plan, which `CollectLevel` builds for level 515270 with no
  view id — its log shows `gaps=0 symbols=0 walls=1`, so no door symbols are selected for it at all. The fix is
  to select the door symbols for a generated plan by level rather than by view id, not to change the arc angles.

- A105's East-elevation guardrail is not missing; the bars are drawn and the 200 dpi gap is sampling. Instrumenting
  the drawn edges in the band 1318–1382 × 288–475 pt names element `933840` (the `SH_1100mm` railing) with 21
  edges there: eight horizontal bars at page y 115–122 mm spanning x 103–175 mm at depth −13054, verticals at
  −7086 and −13064. A 500 dpi crop of the same band with the 0.5 mm tolerance leaves 33 of 44 776 reference
  stroke pixels unmatched (0.1 %) and no extra ink, so the whole guardrail is present. The 35–55 % recall the
  100/200 dpi grids report for those blocks is the thin-line sampling of the reference's embedded raster, the
  same effect documented for A104's boards.

- In A105, the Main Stair Detail's vertical boards and the East soil hatch both matched the supplied Revit
  print at 288 and 600 dpi within a 0.51 mm tolerance in the sampled areas. At 100 dpi, Revit's own High
  and Presentation PDFs scored 85.68/91.18% in the board area and 47.83/51.35% in the soil patch. The
  low-resolution comparison drops thin strokes at different positions depending on the export.
  At three points on the East exterior wall, the encoded PDF tile and the Revit DXF place the
  vertical drafting lines within 0.003 pt. Rasterization moves the apparent position of the same lines.
- In Stair Section, the eight sampled diagonal railing strokes align with the 600 dpi Revit export
  within 0.02 paper points. The corresponding strokes in the 300 dpi Revit export shift by roughly
  0.19 points perpendicular to the rails while retaining a similar integrated width.
- A native graphics override isolates the Sand surface pattern on the curved concrete foundation in
  Stair Section. In the lower part of the isolated patch, matching the RvtIO hatch to the 600 dpi
  Revit export gives a peak at zero translation. The same comparison with the supplied 300 dpi
  export gives an apparent vertical shift of 0.33 paper points.
- The board background still differs in the Main Stair Detail. Three open samples on two timber-clad walls
  read gray 249 in the supplied PDF and in both Revit raster exports, versus 239–243 in RvtIO. Hiding the
  adjacent floor, return wall or curtain mullion in Revit preserved those tones. Changing the graphics
  colours of the cladding and plasterboard and disabling the cladding's render appearance also preserved them.
  RvtIO's ambient trace hit faces of the floor and return wall projected edge-on. Excluding every edge-on
  blocker for the aligned exterior finish made the detail brighter than Revit and increased its 144 dpi
  grayscale MAE from 13.51 to 15.35. For an aligned, patterned exterior finish in a section callout, the
  printer checks whether an edge-on hit is visible from the section plane. The first nearer opaque face
  screens the hit. This keeps visible side faces in the ambient pass. The Main Stair Detail's 144 dpi
  grayscale MAE falls to 13.37. Its 100 dpi line recall moves from 93.88% to 93.83% across the whole sheet
  while the emitted strokes stay the same.

- Further Main Stair Detail controls separated the cladding pattern from background tone. Suppressing wall
  surface patterns left the gray background in place. The sampled board strokes followed the same grid
  within 0.3 paper points. The isolated upper and lower walls both rendered at gray 253 away from their
  strokes. Setting the native view's sunlight to either 0% or 100%, or its cast-shadow intensity to 0%,
  preserved the saved raster in the measured detail.
- Hiding only topography raised the mean board background by 1.2 to 3.4 gray levels in the measured bands.
  Hiding building pads or planting and entourage preserved those backgrounds. The current ambient-caster
  trace attributes the upper wall's local model-space shading entirely to a projected floor slab.
  In the native control, hiding that slab raised the three upper-wall background samples by 0.4 to 0.6 gray levels.
  The terrain contribution and the existing slab contribution must both be accounted for. Applying the
  existing terrain rays to the callout improved the measured lower-right board strip but increased the
  detail's 144 dpi grayscale MAE from 14.04 to 14.18. Denser wall sampling increased it to 14.87. Applying
  the section visibility check to every ambient hit left the measured detail raster unchanged.
- Patterned exterior walls in fine callouts use projected floor silhouettes for the floor contribution.
  The ambient rays keep the local model and terrain contributions. On A105 this brings the background
  closer in all six sampled board regions and reduces the full detail's grayscale MAE at 300 dpi from
  10.55 to 10.38.
- The inward finish of a layered exterior wall in a Fine full-section callout samples terrain up to
  the section plane. Hiding the terrain lightens the sampled surface in A105 Main Stair Detail by
  13.2 gray levels in Revit and 11.5 in RvtIO.
  Counting each ray occluded by the terrain brings the 144 dpi grayscale error in the sampled
  finish from 14.51 to 3.75 without moving its edges.
- A paired control on the left interior finish of wall 849032 in Main Stair Detail measures the wall
  with and without topography in Revit and RvtIO. Across 20 samples, topography darkens the wall by
  9–18 gray levels in Revit and 7–17 in RvtIO. With topography hidden, RvtIO is up to 5 gray levels
  brighter at the left of the strip and up to 8 darker at the right. The residual across the strip
  persists in the model shading with terrain excluded.
- Hiding the adjacent cavity wall 977133 lightens the RvtIO strip by 19.13 gray levels. The same
  control in Revit changes it by 0.02. Hiding the timber-clad wall 845266, about 2.8 m nearer the
  section plane, lightens it by 13.67 levels in the 600 dpi Revit export. The local contact rays
  missed that wall. The printer now uses the section visibility check for edge-on contacts and
  computes wall shadows from the projected opaque faces. It applies the section opening attenuation
  after the model shadow so terrain does not consume the model's ambient light budget.
  In the same crop, the mean absolute error against the 600 dpi reference falls from 4.25 to 1.58
  gray levels at 144 dpi. Hiding the projecting wall in RvtIO lightens the strip by 11.30 levels.
- Use the neutral gray 253 base recorded in the isolated Revit walls for these finishes. The projected
  floor shadow uses the same base colour as the underlying fill. In the lower-left strip of Main Stair
  Detail, hiding the return wall preserved the native background, while local RvtIO rays attributed
  the extra darkness to its edge-on face. Excluding that face from the projected finish's ambient
  calculation and using the neutral base improve the sampled wall regions.

- Native colour overrides in the Main Stair Detail distinguish the railing post, the projected curtain
  mullion and the cut edge of the glass. Revit prints the post and mullion faces at gray 253 in the
  control. The ambient trace in RvtIO found edge-on faces of the intersected floors and mullion above
  the post. Fine callouts drawn through the full section now use the same neutral base and projected
  blockers for aligned railing and mullion faces as cropped details. The section uses the complete
  placed railing body for both drawing and ambient lighting when the generated symbol is already
  expanded alongside a separate rail instance. At 288 dpi, the right mullion junction's mean
  absolute gray error drops from 17.60 to 15.90. A105's dark straight PDF strokes are identical.
  The line-mask recall on that sheet, with the timestamp excluded, changes from 93.8298% to 93.8151%.

- A projected, view-aligned railing face in a Fine full-section callout receives local ambient
  shadows and shadows from opaque surfaces and terrain up to the section plane. This also applies
  to saved top rails and to projected faces on a continuous rail that crosses the cut elsewhere.
  Saved top rails retain shadows from faces projected edge-on, including when the entire rail lies
  behind the cut plane.
  In Main Stair Detail, hiding the Timber Clad wall 234869 in Revit lightens the far rail by 27 gray
  levels. That wall lies beyond the local ambient sampling reach. Retaining the edge-on casters
  lowered the upper rail crop's mean absolute gray error at 432 dpi from 20.02 to 9.22. The four
  sampled rail interiors were 6 to 11 gray levels darker than the supplied Revit print at that stage.
- Hiding the distant Timber Clad wall left those RvtIO samples unchanged. The near
  SIP wall supplied the first ray hit on both saved top rail copies. Its edge-on faces now contribute
  to contact shadows. A separate ray to the section plane measures obstruction by faces with
  projected area and counts each blocked direction once. The upper rail error changes from 9.22 to
  8.32 in the saved view and from 21.75 to 10.95 in the control with the Timber Clad wall hidden.
  The four samples lighten by 9 to 12 levels in that control, compared with 27 levels in Revit.
  In that version, hiding the nearby SIP wall lightened the same samples by 21 to 25 levels in
  RvtIO and by 0 to 3 in Revit.
- The SIP wall has two verified closed cut rings. Edge-on sides of a wall with a closed cut are
  screened from the rail's contact rays in a full-section callout. Faces with projected area still
  obstruct the opening, whose visible fraction now scales the entire incident light at the rail.
  The saved crop error falls from 8.32 to 7.42 at 432 dpi. The distant wall control now lightens
  the four samples by 23 to 30 gray levels, against 27 in Revit. The near-wall control lightens
  the four samples by 0 to 7 levels, against 0 to 3 in Revit.

- In the same callout, the unlayered end of the composite wall below the Level 2 slab prints at
  gray 253 in isolation, 251 with the floors visible and 244–246 with only the terrain visible
  alongside the wall. Editing the wall's layer colours to white leaves the control unchanged.
  The wall receives its neutral base, local shadows from faces with projected area and terrain
  shading sampled toward the section plane. The decoded wall axis distinguishes this end from
  the formed wall surfaces, which keep their saved finish treatment.

| Sheet | Printed | Still different |
|---|---|---|
| A001 Title Sheet | the title text in its stored frame, the five renderings at their stored sizes, the title-block logo, the "How do I" table with its saved title and instruction-band styles, inline help marker, header and 40 evaluated rows at its instance origin, and every revision table with its header and empty body grid to its fixed height | remaining font and baseline differences in schedule text |
| A101 Site Plan | saved primary and secondary terrain contours and labels, property boundaries with fitted dashes and segment tags, roof surfaces with their saved standing seams and skylight openings, cast shadows on the visible terrain and the saved ground plane for supported lighting, planting at saved instance positions, planting tags with their family frames and leaders, the native north marker, the planting schedule at its instance origin and the Solar Analysis viewport title and the model projected with its saved camera and section box, or the complete rendered study when supplied with `--viewport-image`. The site is projected onto the stored rotated view basis and clipped at its saved crop. | detailed planting symbols, other roof surface patterns, setbacks and spot elevations |
| A102 Plans | both plans with solid background room colours from each view's RVT room-name scheme, the room fills' floor surface patterns (`Sand` in the living room, from the carpet material of the sunken floor type's top compound layer, decoded to its line families and printed as drafting-pattern dashes), furniture and fixtures within the saved view range, including the sunken living room, with white hidden-line surfaces from the projected face rings and a silhouette stroke on a 5 mm grid, saved stair treads, cut marks, owned top-rail projections and supported descending paths, plus horizontal tread outlines where the saved plan shape is unavailable, the observation deck's top rails from the view range (the rails stand on the roof below Level 2; the decoded PlanViewRange2 top and bottom clips decide which are visible), horizontal local door and window tags without leaders from their saved anchors and annotation families, the room legend, horizontal local room tags with saved positions, family labels and line frames, and supported single-label leaders, dashed grid centrelines with their stored bubble visibility and leaders, and the visible section marks and the saved circular elevation markers with their sheet references; four continuous dimension chains from the saved linear dimension curves and witness points, using the project length format; seven horizontal text notes with their saved frames and curved leaders | other styles of view references; furniture family symbolic curves and interior edges of overlapping projected geometry; other dimension styles and rotated or rich-text note layouts are outside the supported subset |
| A103 Elevations/Sections | South elevation and the Longitudinal Section cut at its stored plane, including the six saved level heads and their leaders on the section and the faded site; stacked wall layers hide on the silhouette, coincident modeling inks once, coplanar triangulation diagonals not inked, crop-filtered at generation; every visible edge inks, horizontals included — the wall top, the slab and roof outlines, the sills and the ground line all print, as the reference page shows (its drawing on this sheet travels as a raster image, so the vector layer alone lacks those horizontals and must not be used as the target); a section keeps both its cut profile (the roof slab at z=6898/7178) and the projected horizontals behind the plane, and carves the cross-section out of every solid the plane passes through (wall ends, slab edges, jambs); work below the lowest decoded level prints too (the foundation walls and their hatch down to z=-6302); level lines follow their datum envelopes near the crop with a label-margin cap for narrow viewports, and the grids dash coarsely ([36 9 9 9] pt from the grid type's line pattern), as the reference does | remaining footing and grade edges and detail-specific representations. Some projected interior edges and site shading still differ from the reference |
| A104 Elev/Sec/Det | West and Building Section, four construction details at their stored viewport positions, level and grid heads, nested callout boundaries and sheet references, roof batt insulation with authored breaks and masks, drafting hatch in matching cut material layers | other annotation families, some cut and projected material graphics, and the remaining in-detail 2D geometry |
| A105 Elev/Stair Sections | Stair Section including the surrounding building cut at its stored plane and crop with restored level lines, Main Stair Detail on the file's own crop frame with grid bubbles and the three in-crop level bands at the reference heights, Stair Section grid heads from their full saved envelope with annotation crop disabled, East elevation, hidden lines removed; a railing's continuous rails print as the long diagonals they project across the stair, as the reference page shows, and its balusters stay; the crop filter runs in the true slice (origin-relative rectangle offset by the view origin); cut edges ink with their own category's pen; treads and risers included (they are `OST_StairsTrisers` and their mass hides the stair-body projection edges the reference hides) | the fine stair-profile linework the reference draws as coarse-detail graphics (this page's drawing is raster, so the vector comparison cannot judge it) and the level-line ends at the reference's own markers (bubble positions not decoded) |

### Six-sheet checkpoint at `b996a4a1`

Both columns show recall / precision in percent against the same six-page Revit export.
The raster scores use `tools/parity/score.py` at 100 dpi with grayscale ink below 140
and a five-by-five-pixel matching window.
For the last shading change, A001–A104 were pixel-identical after masking the print timestamp.
Targeted 144 dpi comparisons found zero changed pixels in A103 Longitudinal Section, A104 West
(including ground and hatch), A104 Building Section and A104 Typical Wall Section.

| Sheet | `rvt_prt` at `b12e943` → checkpoint | Raster at `b12e943` → checkpoint |
|---|---|---|
| A001 | 99.40 / 99.96 → 100.00 / 100.00 | 20.61 / 36.13 → 98.65 / 99.10 |
| A101 | 92.36 / 56.57 → 100.00 / 48.87 | 37.10 / 60.93 → 97.81 / 95.57 |
| A102 | 84.14 / 92.19 → 100.00 / 99.90 | 51.43 / 73.02 → 97.04 / 99.08 |
| A103 | 91.57 / 71.45 → 100.00 / 48.77 | 44.98 / 71.68 → 98.99 / 96.17 |
| A104 | 79.08 / 64.12 → 100.00 / 56.06 | 36.30 / 56.07 → 98.07 / 95.27 |
| A105 | 88.40 / 64.75 → 100.00 / 46.60 | 31.56 / 78.60 → 94.15 / 94.25 |

On A105 Stair Section, the projected upright mullion's grayscale mean absolute error falls from
8.63 to 3.84 at 288 dpi against the reference. The neighboring wall end falls from 27.91 to 22.87.
The full suites passed on .NET 10 (15,082 passed) and .NET 8 (15,078 passed), with 541 fixture
tests skipped on each target.

### Remaining A105 stair glazing tone

In the Revit 2022 Presentation PDF, sample the lower Stair Section pane in 2 × 2 pt windows
centered at (500, 613), (525, 615), (552, 619), (514, 653), (540, 665), (501, 680), (510, 710)
and (540, 725), in PDF page coordinates measured from the top left. Rasterize the windows at
288 dpi and take the median grayscale in each. Hiding the main terrain lightens the pane by a
median 34 gray levels. Hiding the terrain associated with the building pad adds about 10.
Hiding both adds 46. Hiding the building pad itself has a median effect of zero.

Moving the main terrain vertically also moves its associated terrain and pad. Raising that
group by four feet darkens the pane by a median 16 gray levels, and lowering it lightens it
by 17. Raising the building pad alone changes the associated terrain mesh and darkens the
pane by 11. A direct move of the associated terrain left the exported mesh and tone unchanged.

Using the existing screen-space occupancy kernel on the terrain triangles from Revit's
view-specific geometry, including the faces generated at the section cut, gives median
changes of −15.92, +14.37 and −10.36 respectively for those three moves. On the uncut model
geometry, the same calculation gives −0.78, +2.04 and +11.25. The cut geometry also reproduces
the effect of hiding pad-associated terrain (about +9), while hiding the main terrain yields
only about +8 of the +34 observed. The viewport-specific cut terrain remains the lead for
matching the pane's tone. Ordinary model-space rays gave the pad-associated terrain more
influence than the main terrain, reversing the measured effect.
