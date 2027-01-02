using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using RvtIO.BuiltIns;
using RvtIO.Families;
using RvtIO.Geometry.Meshing;
using RvtIO.Meshes;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>The script a page computes the types of a family with, run in Node, gives what <see cref="ElementMeshes"/> gives:
/// the same refusals, elements, materials and triangles, with corners and normals to 1e-9. Without Node on the PATH the
/// comparisons are skipped.</summary>
public partial class FamilyTypeProgramTests
{
    private const double Scale = 0.3048, Tolerance = 1e-9;
    private const long Width = 100, Height = 101, Diameter = 102, Radius = 103, Depth = 105, Offset = 106, Tilt = 107;
    private const long Finish = 200, Visible = 201;

    // The materials of the synthetic families, and the graphics style 5 that gives material 9.
    private static bool IsMaterial(int id) => id is 7 or 8 or 9;

    internal static int MaterialOf(GeoFace face) =>
        face.RenderStyleId is { } own && IsMaterial(own) ? own
        : face.NestedRenderStyleId is { } nested && IsMaterial(nested) ? nested
        : face.GeometryStyle == 5 ? 9 : 0;

    [Fact]
    public void TheScriptCanStandInAPage()
    {
        Assert.NotEmpty(RvtFamilyTypeProgram.Script);
        Assert.DoesNotContain("<!--", RvtFamilyTypeProgram.Script);
    }

    // A page computes the types from its own copy of the model: a member added here reaches the page only when
    // FamilyTypeProgram writes it and family_types.js reads it, and the comparisons below see its loss only in a family that
    // uses it.
    [Theory]
    // The saved values tell a type that moves a plane of an instance or the profile of a sweep (FamilyHeldPlane); C# writes that
    // refusal for each type, as it does for a type that gives another text to one of them (MovedTexts). The shape the file stores,
    // for the types shaped as saved that the model does not compute (StoredShape), is written as a program of its own. The holds
    // whose offsets a loaded family places (HeldCalcs) are solved in C# only.
    [InlineData(typeof(FamilyPreparation), "Carried ComputedValues Elements Faces HeldCalcs MeasurementBaseline Model MovedTexts Nested Refusal SavedValues StoredShape")]
    // The faces of a carried instance, cut or not, are triangulated in C#, which writes the triangles. Whether it is a drawing is
    // read in C# only, where it decides whether the instance is taken along (IsTakenAlong).
    [InlineData(typeof(CarriedInstance), "Cut Drawing Faces Inputs Material Why")]
    // The corners of a loaded profile that its sketch leaves to close (Meetings) are checked in C# only, as the sweeps are built.
    // The forms no type draws are compared with the saved state in C# only; what they tie is among the equations. The planes of
    // instances and the profiles of sweeps held as saved are checked in C#, which writes the refusal of each type that moves one;
    // the formulas of loaded profile families are calculated in C#, which gives each type the lengths they give it (ComputedValues). Where the planes of a model are (Places) is read in C#
    // only, for the model of a loaded family (FamilyHeldPlaces). The parameters that give the faces of a combination a material
    // (FaceMaterialParameters) are checked in C#, which writes the refusal of each type that stores a material for one. The places a
    // type holds where they are stored (HoldOrder) are found in C#, which writes them as "holds"; the page anchors them.
    [InlineData(typeof(FamilyModel),
        "Apart ArcEnds Combinations CutForms Equations Extrusions FaceMaterialParameters Frozen Guides HeldPlanes HoldOrder Measured Meetings Parallels Placements Places ProfileFormulas Revolutions Stays Stored Sweeps TurnedLegs UnseenExtrusions UnseenRevolutions UnseenSweeps Variables VoidCutParameters")]
    [InlineData(typeof(FamilyArcEnd), "Angle CenterU CenterV Radius SourceElementId Span U V")]
    // The angle that measures an arc is a variable the page is given, which puts the ends from the way the arc is drawn (Base).
    [InlineData(typeof(FamilyArcSpan), "Base Factor Variable")]
    // A verified stay refuses no type, so the page is told of the others only.
    [InlineData(typeof(FamilyStay), "ElementId Variables Verified")]
    // The lines of the legs along no axis (Slants) are written as "slants" and read by the page.
    [InlineData(typeof(FamilySweep), "Arcs Bends CapEdgeCaps CapsTurned Closed ElementId Gaps Lean Loops MaterialParameterId MaxSegment Normal On Path ProfileAt RingsByRule Slants Steps Swing Turn VisibilityParameterId")]
    [InlineData(typeof(FamilySlant), "From HeldEnd HeldStart Own Tangent To")]
    [InlineData(typeof(FamilySlantTangent), "Centre Radius Side")]
    [InlineData(typeof(FamilyTurn), "Angle Centre Mid Radius")]
    [InlineData(typeof(FamilyStep), "Axis Way")]
    [InlineData(typeof(FamilyGap), "First Second")]
    [InlineData(typeof(FamilyApart), "First Second SourceElementId")]
    [InlineData(typeof(FamilyVariable), "Anchored Stored")]
    [InlineData(typeof(FamilyEquation), "Constant IsOffset IsWeak KeepsShape Level MustHold ParameterId Sign SlopeFunction SlopeObtuse SlopeParameterId SourceElementId Terms TrigParameterId TrigSine WorkPlane")]
    [InlineData(typeof(FamilySlopeFunction), "Cosine Sine Tangent")]
    [InlineData(typeof(FamilyTerm), "Coefficient Variable")]
    [InlineData(typeof(FamilyVertex), "X Y Z")]
    [InlineData(typeof(FamilyExtrusion), "Arcs Axis Blend ElementId End Lean Loops MaterialParameterId Materials Paint Start VisibilityParameterId")]
    [InlineData(typeof(FamilyBlend), "Arcs EndInward Loop StartInward Steps")]
    [InlineData(typeof(FamilyBlendStep), "Across Apex OnStart Segment")]
    [InlineData(typeof(FamilyArcSegment), "CenterU CenterV Facets Quarters Radius RadiusV StartQuarter Way")]
    // A whole turn is one whose angles the page is not given.
    [InlineData(typeof(FamilyRevolution), "Arcs Axis AxisAlong AxisPosition ElementId EndAngle EndAngleParameterId Gaps IsWholeTurn Lean Loops MaterialParameterId Materials Normal PlanePosition Sense StartAngle StartAngleParameterId VisibilityParameterId")]
    [InlineData(typeof(FamilyCombination), "ElementId Members Paint Spared Voids")]
    // What the marks of a combination say (Marks) is matched to the pieces of the saved state in C#, which writes the pieces.
    [InlineData(typeof(FamilySplitPaint), "Axis Lines Looks Marks Order Pieces Regions Runs Tags Used Whole")]
    [InlineData(typeof(FamilySplitLine), "Along End Start Way")]
    [InlineData(typeof(FamilyStoredPlaces), "MaterialParameterId Parameters Variables VisibilityParameterId Why")]
    // The symbols and the resolved selection are read in C#. The page gets the result for each type.
    [InlineData(typeof(FamilyPlacement), "Array Basis ElementId Flex Leg MasterSymbolId Origin SelectionResolved Spin SymbolId Turn VisibilityParameterId")]
    // The turn of an instance by a labelled angle: the page turns the basis as C# does (spunBasis).
    [InlineData(typeof(FamilyAngleTurn), "Across Directed Factor Normal ParameterId Stored")]
    // The page turns an instance on a leg by what a type gives it; the equations that place it, the planes it is held by and the sign of its far plane are read in C# only.
    [InlineData(typeof(FamilyLegTurn), "Across Along Back Factor LengthParameterId MarkerSign Normal OffLegParameterId OnLegEquation OnMarkerEquation ParameterId RunParameterId Stored")]
    [InlineData(typeof(FamilyStandTurn), "Across AtEnd EndParameterId EndStored Factor Fixed Frame ImageTag LineParameterId LineStart LineStored Normal RevolutionId StartParameterId StartStored Used")]
    // Whether a type refuses an array for its count is decided in C#, which writes that refusal for each type; the page hides
    // the members beyond the count. The radius of a radial array (RadiusParameterId) is refused the same way, and whether a
    // relation reads a member between the first and the last (BetweenRead) is asked for that refusal alone.
    [InlineData(typeof(FamilyArrayPlace), "ArrayId BetweenRead CountParameterId Cutter Index LastHeld RadiusParameterId Stored")]
    // The planes of the host stretch an instance by a change of one number of its loaded family, which the page adds to it.
    [InlineData(typeof(FamilyFlex), "ParameterId Variable")]
    // The leg a face of a sweep is swept along only names it among the faces of a loaded family, in C# (FamilyHeldPlaces).
    [InlineData(typeof(FamilyFaceKey), "Kind Leg Loop Segment")]
    [InlineData(typeof(FamilyFaceKind), "EndCap Side StartCap")]
    // Given says which materials the host gives: the program writes the parameter of only those faces.
    // Variants are the drawings a parameter that chooses the type gives an instance: the program writes them as shapes of the family.
    [InlineData(typeof(NestedPlacementState), "Given Shape Stored Variants")]
    // Link, formulas, types, type values and typed texts of a loaded family are read in C# only; what turns its profile turns the basis of a
    // placement, which the page is given. Whether the model is of the relations alone is used in C# only, for the proof of a plane
    // that stays (FamilyHeldPlaces), as is whether it is of the planes alone (PlanesOnly). The instances a loaded family holds (Inner) are solved by the page too; those taken from its document (Kept) are written as "taken". The form that stands in
    // for the face the family is placed on (StandIn) is written as "standIn" and left out of the faces the page draws. The faces
    // of an imported drawing or free form are written as "imports", refined for smooth free forms. Type names are only read in C#.
    [InlineData(typeof(NestedShape), "Formulas Imports Inner IsCutter Kept Link Matched Model PlanesOnly RefinedImports RelationsOnly StandIn Stored TurnedBy TypeNames TypeValues TypedTexts Types Voids")]
    public void TheModelHasNoMemberThePageWasNotToldOf(Type type, string members)
    {
        var found = (type.IsEnum ? Enum.GetNames(type) : type
                .GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .Select(property => property.Name).Where(name => name != "EqualityContract"))
            .Order(StringComparer.Ordinal);

        Assert.True(string.Join(' ', found) == members, $"{type.Name} has the members '{string.Join(' ', found)}'. Pass a new one "
            + "to the page (FamilyTypeProgram.cs and family_types.js) unless only C# reads it, then list it here.");
    }

    // The page tells a void that a loaded family does not let cut by the parameter's value: it has to be given that value, or the
    // void cuts there while C# leaves it out.
    [Fact]
    public void AParameterThatLetsAVoidOfALoadedFamilyCutIsGivenToThePage() =>
        Assert.Contains(4242L, FamilyTypeProgram.ReadBy(Model(SyntheticFamily.Leaf())
            with { VoidCutParameters = new Dictionary<int, long> { [7] = 4242 } }));

    [SkippableFact]
    public void ABoxIsComputedAsInCSharp()
    {
        var codes = AssertSame(Prepared(Model(SyntheticFamily.Leaf())),
            [(Width, 3), (Height, 2)], [(Width, 5), (Height, 4)], [(Width, 0), (Height, 2)], [(Width, 3)],
            [(Width, double.NaN), (Height, 2)]);

        Assert.Equal(["", "", "degenerate-geometry", "underdetermined", "inconsistent"], codes);
    }

    // A side of the profile that may turn has a place for each end and a wish to stay level that the other relations may overrule.
    [SkippableFact]
    public void ASideThatTurnsIsComputedAsInCSharp()
    {
        var codes = AssertSame(Prepared(Model(FamilyTurningLineTests.Records())),
            [(Width, 3), (Height, 2), (Offset, 0)], [(Width, 3), (Height, 2), (Offset, 0.25)]);

        Assert.Equal(["", ""], codes);
    }

    // The bottom of the blend follows the width; its top stays, and its end face looks into the solid as stored.
    [SkippableFact]
    public void ABlendIsComputedAsInCSharp()
    {
        var codes = AssertSame(Prepared(Model(SyntheticFamily.Blend(topInward: true))),
            [(Width, 3), (Height, 2)], [(Width, 5), (Height, 4)], [(Width, 0), (Height, 2)]);

        Assert.Equal(["", "", "degenerate-geometry"], codes);
    }

    // A pivot of two relations that nearly repeat is rounding noise with double right sides; the page, like C#, eliminates the right
    // sides as exact fractions where the doubles find the relations contradicting each other.
    [SkippableTheory]
    [InlineData(38, 0.375)]
    [InlineData(40, 0.375)]
    [InlineData(42, 0.375)]
    [InlineData(44, 0.375)]
    [InlineData(38, 0.625)]
    [InlineData(40, 0.625)]
    [InlineData(42, 0.625)]
    [InlineData(44, 0.625)]
    public void RelationsThatHoldExactlyAreComputedAsInCSharp(int bits, double wanted)
    {
        double nearly = 1 + Math.ScaleB(1, -bits);
        FamilyVariable[] variables = [new(0.1, false), new(0.3, false), new(0.2, true), new(0, true), new(1, true), new(0, true), new(0.1, true)];
        FamilyEquation[] equations =
        [
            new([new(0, 1), new(1, 1), new(2, 1)], null, 1, 0.7, 10),
            new([new(0, 1), new(1, nearly), new(2, 1)], null, 1, 0.7 + Math.ScaleB(wanted, -bits), 11),
            new([new(1, 1)], null, 1, wanted, 12),
        ];
        var box = new FamilyExtrusion(20, [[new(0, 3, -1), new(1, 3, -1), new(1, 4, -1), new(0, 4, -1)]], 2, 5, 6,
            new Dictionary<FamilyFaceKey, int>(), null, null);

        var codes = AssertSame(Prepared(new FamilyModel(variables, equations, [box])), [(Width, 3)]);

        Assert.Equal([""], codes);
    }

    // Each circle of a blend has facets of its own, more than the page cuts a circle into, so the sides meet the facets of both.
    [SkippableFact]
    public void ABlendOfCirclesIsComputedAsInCSharp()
    {
        var codes = AssertSame(Prepared(Cone()), [(Width, 3)], [(Width, 0.5)]);

        Assert.Equal(["", ""], codes);
    }

    // Weak relations that disagree are let go in the page as in C# where nothing shown is tied to them, and refuse the type where a
    // form stands on what they tie.
    [SkippableFact]
    public void WeakRelationsThatDisagreeAreAllowedAsInCSharp()
    {
        var free = AssertSame(Prepared(FamilySolverTests.Disagreeing()), [(Width, 3)], [(Width, 4)]);
        var model = FamilySolverTests.Disagreeing();
        var second = new FamilyExtrusion(21, model.Extrusions[0].Loops, 2, 7, 6, new Dictionary<FamilyFaceKey, int>(), null, null);
        var tied = AssertSame(Prepared(model with { Extrusions = [model.Extrusions[0], second] }), [(Width, 3)], [(Width, 4)]);

        Assert.Equal(["", ""], free);
        Assert.Equal(["inconsistent", "inconsistent"], tied);
    }

    // What a verified group that stays or a held place reads counts as well, though the page is told of neither for itself.
    [SkippableFact]
    public void WeakRelationsThatDisagreeOnWhatOnlyCSharpReadsAreRefusedAsInCSharp()
    {
        var model = FamilySolverTests.Disagreeing();
        int weak = model.Equations.Count - 1;
        var stays = AssertSame(Prepared(model with { Stays = [new([7], 20, true)] }), [(Width, 3)], [(Width, 4)]);
        var held = AssertSame(Prepared(model with
        {
            HeldPlanes = [new FamilyHeldPlane(60, [], "plane") { Offsets = [new(1, 0, 0, weak)] }],
        }), [(Width, 3)], [(Width, 4)]);

        Assert.Equal(["inconsistent", "inconsistent"], stays);
        Assert.Equal(["inconsistent", "inconsistent"], held);
    }

    // A place of a loaded family that depends on which weak relation is let go is none a host can read: the instance is refused,
    // whether it draws forms or cuts them, in the page as in C#.
    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnUnsettledPlaceOfALoadedFamilyIsRefusedAsInCSharp(bool place)
    {
        var loaded = FamilySolverTests.Disagreeing();
        if (place) loaded = loaded with { Places = new Dictionary<(int, int), int> { [(90, 0)] = 7 } };
        var shape = new NestedShape
        {
            Link = new(999, 1, 5, new Dictionary<long, long>()), Model = loaded,
            Formulas = new FamilyFormulas(null!, null!, new Dictionary<long, FamilyFormulas.Row>
            {
                [Width] = new(Width, StorageType.Double, null, false, new(3)),
            }, []),
            TypeValues = new Dictionary<long, double> { [Width] = 3 },
        };
        var placement = new FamilyPlacement(80, 61, 61, [0, 0, 0], [[1, 0, 0], [0, 1, 0], [0, 0, 1]], null);
        var stored = FamilyNested.Faces(new NestedSolution(shape, [.. loaded.Variables.Select(variable => variable.Stored)], [0, 0, 0]), placement)
            .ToDictionary(face => (face.ElementId, face.Key), face => face.Face);
        var box = Model(SyntheticFamily.Leaf());
        var host = Prepared(box);
        var drawing = host with
        {
            Model = box with { Placements = [placement] }, Elements = [.. host.Elements!, 80],
            Nested = new Dictionary<int, NestedPlacementState> { [80] = new(shape, stored) },
        };
        var records = SyntheticFamily.Leaf() with { Symbols = [new FamilySymbolRecord(61, 999, [], new Dictionary<int, FamilyLocalPlane>())] };
        var world = CutterWorld.Document(new CutterOptions(), CutterWorld.Type(3), CutterWorld.Type(2));
        Assert.Null(ElementMeshes.ComputeFamilyType(world, 1).Refusal);
        var family = world.RawData.Family!;
        var cutting = family.Prepared! with
        {
            Nested = family.Prepared.Nested!.ToDictionary(item => item.Key, item => item.Value with { Shape = Unsettled(item.Value.Shape) }),
        };

        Assert.Equal(place ? "underdetermined" : null, Same(drawing, records, new Dictionary<long, double> { [Width] = 5, [Height] = 4 }));
        Assert.Equal(place ? "underdetermined" : null, Same(cutting, family.Records!, ElementMeshes.ValuesOf(world.FamilyTypes!.Types[1])));

        // The cutter with a plane of its own that two unlocked dimensions hold at two places.
        NestedShape Unsettled(NestedShape cutter)
        {
            int free = cutter.Model.Variables.Count;
            var places = cutter.Model.Places.ToDictionary(item => item.Key, item => item.Value);
            if (place) places[(90, 0)] = free;
            return new NestedShape
            {
                Link = cutter.Link, Formulas = cutter.Formulas, TypeValues = cutter.TypeValues, Types = cutter.Types, IsCutter = cutter.IsCutter,
                StandIn = cutter.StandIn, Voids = cutter.Voids, Stored = cutter.Stored, Matched = cutter.Matched,
                Model = cutter.Model with
                {
                    Variables = [.. cutter.Model.Variables, new(0, false)], Places = places,
                    Equations = [.. cutter.Model.Equations, FamilySolverTests.Unlocked(1, 13, (free, 1)), FamilySolverTests.Unlocked(2, 14, (free, 1))],
                },
            };
        }

        static string? Same(FamilyPreparation prepared, FamilyRecords records, IReadOnlyDictionary<long, double> values)
        {
            var expected = ElementMeshes.ComputeShape(prepared, records, values, MaterialOf, 0);
            var (data, _) = FamilyTypeProgram.Describe(prepared, records, [values], MaterialOf, IsMaterial, Scale, 0);
            Compare([expected], Run(data), "synthetic", prepared);
            return expected.Refusal?.Code;
        }
    }

    // The second segment of two unlocked ones yields only where the first reference alone moves, in the page as in C#.
    [SkippableFact]
    public void TheSecondOfTwoUnlockedSegmentsIsDecidedAsInCSharp()
    {
        FamilyModel Tied(FamilyModel model) => model with
        {
            Extrusions = [model.Extrusions[0], new(21, model.Extrusions[0].Loops, 2, 7, 6, new Dictionary<FamilyFaceKey, int>(), null, null)],
        };

        var first = AssertSame(Prepared(Tied(FamilySolverTests.TwoSegments())), [(Width, 3)], [(Width, 4)]);
        var last = AssertSame(Prepared(Tied(FamilySolverTests.TwoSegments(pinRight: false))), [(Width, 3)], [(Width, 4)]);

        Assert.Equal(["", ""], first);
        Assert.Equal(["", "inconsistent"], last);
    }

    // The sides of a blend whose corners are joined by pairs are fans from a corner to a segment, in the page as in C#.
    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ABlendJoinedByPairsIsComputedAsInCSharp(bool clockwise)
    {
        var (model, _) = FamilyExtrusionTests.Funnel(6, clockwise);
        // Only the first corner follows the width.
        model = model with { Variables = [.. model.Variables.Select((variable, i) => variable with { Anchored = i != 0 })] };

        var codes = AssertSame(Prepared(model), [(Width, 3)], [(Width, 2.5)]);

        Assert.Equal(["", ""], codes);
    }

    // The painted face keeps its paint in the page too, where the type gives the others another material.
    [SkippableFact]
    public void APaintedFaceIsComputedAsInCSharp()
    {
        var prepared = Prepared(Model(SyntheticFamily.Leaf().WithExtrusion(e => e with
        {
            PaintedFaces = new Dictionary<int, int> { [3] = 7 },
        }) with { Associations = [new(SyntheticFamily.Extrusion, -1002107, Finish)] }));

        var codes = AssertSame(prepared, [(Width, 3), (Height, 2), (Finish, 8)], [(Width, 5), (Height, 4), (Finish, 9)]);

        Assert.Equal(["", ""], codes);
        var element = Assert.Single(ElementMeshes.ComputeShape(prepared, null,
            new Dictionary<long, double> { [Width] = 3, [Height] = 2, [Finish] = 8 }, MaterialOf, 0).Elements!);
        Assert.Equal([7, 8], element.Meshes.Select(mesh => mesh.MaterialId).Order());
    }

    // At the narrow width the slanted side crosses the side facing it.
    [SkippableFact]
    public void ASlantedSideIsComputedAsInCSharp()
    {
        var codes = AssertSame(Prepared(Model(FamilyModelBuilderTests.Trapezoid())),
            [(Width, 3), (Height, 2)], [(Width, 5), (Height, 4)], [(Width, 0.4), (Height, 2)]);

        Assert.Equal(["", "", "degenerate-geometry"], codes);
    }

    // The angle that holds the slanted side gives its relation a slope that is no whole number (from the front plane, tan of
    // atan 2 is a double with a denominator of 2^51): the page eliminates it as exactly as C# does, and turns the fractions
    // into doubles as C# does. Nine feet deep, the upper end goes past the left side.
    [SkippableTheory]
    [InlineData(3)]
    [InlineData(5)]
    public void ASlantedSideAtItsAngleIsComputedAsInCSharp(int plane)
    {
        var codes = AssertSame(Prepared(Model(FamilyModelBuilderTests.SlopedTrapezoid(Depth, FamilyRules.LockedSegmentFlag, plane))),
            [(Width, 3), (Height, 2), (Depth, 1)], [(Width, 4), (Height, 2), (Depth, 2)], [(Width, 4), (Height, 2), (Depth, 9)]);

        Assert.Equal(["", "", "degenerate-geometry"], codes);
    }

    // The label of the angle that holds a slanted side gives its relation the tangent of the type's value, which the page takes
    // as C# does: the same corners, the right angle refused, a type without the label left underdetermined, and so is a label on
    // the other side of a right angle than the one it was saved on, or below zero, at zero or a half turn or beyond.
    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASlantedSideWhoseLabelGivesItsSlopeIsComputedAsInCSharp(bool obtuse)
    {
        double Side(double angle) => obtuse ? Math.PI - angle : angle;
        (long, double)[] Type(double angle) => [(Width, 4), (Height, 2), (Depth, 2), (Tilt, angle)];
        var saved = Side(Math.Atan(2));
        var codes = AssertSame(Prepared(Model(FamilyModelBuilderTests.SlopedTrapezoid(Depth, FamilyRules.LockedSegmentFlag,
                value: saved, parameter: Tilt))),
            Type(saved), Type(Side(Math.Atan(4))), Type(Side(Math.Atan(3))), Type(Math.PI / 2), [(Width, 4), (Height, 2), (Depth, 2)],
            Type(Math.PI - saved), Type(-0.5), Type(0), Type(Math.PI), Type(4), Type(double.NaN));

        Assert.Equal(["", "", "", "inconsistent", "underdetermined", "inconsistent", "inconsistent", "inconsistent", "inconsistent",
            "inconsistent", "inconsistent"], codes);
    }

    // A label on the angle of the slanted side puts its upper end along the plane by the tangent of the value of a type; a value
    // on the other side of a right angle than the saved one, none and a right angle are refused, with the ends level too.
    [SkippableFact]
    public void ALabelledAngleOfASlantedSideIsComputedAsInCSharp()
    {
        var codes = AssertSame(Prepared(Model(FamilyModelBuilderTests.SlopedTrapezoid(Depth, FamilyRules.LockedSegmentFlag, 5,
                parameter: 103))),
            [(Width, 3), (Height, 2), (Depth, 1), (103, Math.Atan(2))], [(Width, 3), (Height, 2), (Depth, 2), (103, Math.PI - Math.Atan(1))],
            [(Width, 3), (Height, 2), (Depth, 1), (103, 0)], [(Width, 3), (Height, 2), (Depth, 0), (103, 0)],
            [(Width, 3), (Height, 2), (Depth, 1), (103, Math.PI / 2)], [(Width, 3), (Height, 2), (Depth, 1), (103, double.NaN)],
            [(Width, 3), (Height, 2), (Depth, 0), (103, Math.PI / 2)]);

        Assert.Equal(["", "inconsistent", "inconsistent", "inconsistent", "inconsistent", "inconsistent", "inconsistent"], codes);
    }

    // The same from the plane along the depth, where both ends along the plane are put and the angle puts one end across it, to
    // the left or to the right as the file draws the side: a right angle has no run along it, for any end across, and so is refused.
    [SkippableTheory]
    [InlineData(1.0)]
    [InlineData(2.0)]
    public void ALabelledAngleToAPlaneAlongTheDepthIsComputedAsInCSharp(double upper)
    {
        var codes = AssertSame(Prepared(Model(FamilyModelBuilderTests.SlopedTrapezoid(Depth, FamilyRules.LockedSegmentFlag, 3,
                parameter: 103, upper: upper))),
            [(Width, 3), (Height, 2), (Depth, 1), (103, Math.Atan(0.5))], [(Width, 3), (Height, 2), (Depth, 2), (103, Math.PI - Math.Atan(0.5))],
            [(Width, 3), (Height, 2), (Depth, 1), (103, Math.PI / 2)], [(Width, 3), (Height, 2), (Depth, 1), (103, -Math.PI / 2)],
            [(Width, 3), (Height, 2), (Depth, 1), (103, Math.PI / 2 + 1e-12)], [(Width, 3), (Height, 2), (Depth, 1), (103, double.NaN)]);

        Assert.Equal(["", "inconsistent", "inconsistent", "inconsistent", "inconsistent", "inconsistent"], codes);
    }

    // A side whose slope a label gives may not hold the group it is the oldest element of where a type turns it; at the saved
    // angle it stays, and the page refuses the turned type as C# does.
    [SkippableFact]
    public void ASideWhoseSlopeALabelGivesHoldsItsGroupOnlyAtTheSavedAngleAsInCSharp()
    {
        var records = FamilyModelBuilderTests.SlopedTrapezoid(Depth, FamilyRules.LockedSegmentFlag, 5, parameter: 103)
            .Without(30).Without(32).Without(23);
        var codes = AssertSame(Prepared(Model(records with { SourceIds = new Dictionary<int, long> { [42] = 10 } })),
            [(Width, 3), (Height, 2), (103, Math.Atan(2))], [(Width, 3), (Height, 2), (103, Math.Atan(1))]);

        Assert.Equal(["", "unverified-anchor"], codes);
    }

    // An end of an arc that only a side whose slope a label gives holds is refused by the page as by C# at an angle other than the
    // saved one, where the end stays where it is stored; held at its slope by an unlabelled angle, the side puts the end where it
    // meets the circle in both.
    [SkippableFact]
    public void AnEndOfAnArcOnASideWhoseSlopeALabelGivesIsRefusedAsInCSharp()
    {
        var leaning = SyntheticArcs.LeaningFrontLeaf();
        double saved = leaning.AngularDimensions![0].Value;
        var kept = leaning with { AngularDimensions = [leaning.AngularDimensions[0] with { ParameterId = -1 }] };

        var turning = AssertSame(Prepared(Model(leaning)), [(Width, 3), (Height, 2), (Radius, 1.6), (Tilt, saved)],
            [(Width, 3), (Height, 2), (Radius, 1.7), (Tilt, saved + 0.05)]);
        var held = AssertSame(Prepared(Model(kept)), [(Width, 3), (Height, 2), (Radius, 1.6)], [(Width, 3), (Height, 2), (Radius, 1.7)]);

        Assert.Equal(["", "underdetermined"], turning);
        Assert.Equal(["", ""], held);
    }

    // The same where the end of the arc is a fixed offset from the end of the labelled side: the page refuses every type that turns
    // the side as C# does, and puts the end where the side keeps its slope.
    [SkippableFact]
    public void AnEndOfAnArcAnOffsetFromASideWhoseSlopeALabelGivesIsRefusedAsInCSharp()
    {
        var offset = SyntheticArcs.OffsetFrontLeaf();
        double saved = offset.AngularDimensions![0].Value;
        var kept = offset with { AngularDimensions = [offset.AngularDimensions[0] with { ParameterId = -1 }, offset.AngularDimensions[1]] };

        var turning = AssertSame(Prepared(Model(offset)), [(Width, 3), (Height, 2), (Radius, 1.6), (Tilt, saved - 0.02)],
            [(Width, 3), (Height, 2), (Radius, 1.6), (Tilt, saved)], [(Width, 3), (Height, 2), (Radius, 1.6), (Tilt, saved + 0.02)]);
        var held = AssertSame(Prepared(Model(kept)), [(Width, 3), (Height, 2), (Radius, 1.6)], [(Width, 3), (Height, 2), (Radius, 1.7)]);

        Assert.Equal(["underdetermined", "", "underdetermined"], turning);
        Assert.Equal(["", ""], held);
    }

    // An unlocked height dimension beside the driving height label is not made mandatory by a free end of a circle of quarters:
    // both the saved and a taller type compute in C# and the page, while the unlocked zero-length dimension that holds the joined
    // end is still checked.
    [SkippableFact]
    public void AnUnlockedHeightBesideDrivingHeightIsNotCheckedForAFreeEndAsInCSharp()
    {
        var free = AssertSame(Prepared(Model(SyntheticArcs.QuarterDiscWithUnlockedHeight())),
            [(Width, 3), (Height, 2), (Diameter, 3)], [(Width, 3), (Height, 3), (Diameter, 3)],
            [(Width, 3), (Height, 2), (Diameter, 2)]);
        var held = AssertSame(Prepared(Model(SyntheticArcs.QuarterDiscWithUnlockedHeight(held: true))),
            [(Width, 3), (Height, 2), (Diameter, 3)], [(Width, 3), (Height, 3), (Diameter, 3)]);

        Assert.Equal(["", "", ""], free);
        Assert.Equal(["", ""], held);
    }

    // A free end of an arc that only an unlocked length puts: the page checks the length as C# does, so the type where it would
    // yield to the angle taken at the end is refused in both.
    [SkippableFact]
    public void AFreeEndOfAnArcThatOnlyAnUnlockedLengthPutsIsCheckedAsInCSharp()
    {
        var leaf = SyntheticArcs.RoundedLeaf();
        var free = leaf with { ArcEndAngles = [.. leaf.ArcEndAngles!.Where(held => !(held.ArcLineId == 45 && held.End == 1))] };
        var model = Model(free.Add(SyntheticFamily.Linear(70, 1, 12, [(5, 0, -1), (42, 0, 0)], [FamilyRules.UnlockedSegmentFlag],
            [-1], [0.25])));

        var codes = AssertSame(Prepared(model), [(Width, 3), (Height, 2), (Radius, 0.25)], [(Width, 3), (Height, 2), (Radius, 0.4)]);

        Assert.Equal(["", "inconsistent"], codes);
    }

    // The same end put by a labelled length, where only an unlocked radius holds the circle of the arc.
    [SkippableFact]
    public void AFreeEndOfAnArcWhoseCircleOnlyAnUnlockedRadiusHoldsIsCheckedAsInCSharp()
    {
        var leaf = SyntheticArcs.RoundedLeaf();
        var free = leaf with
        {
            ArcEndAngles = [.. leaf.ArcEndAngles!.Where(held => !(held.ArcLineId == 45 && held.End == 1))],
            RadialDimensions = [.. leaf.RadialDimensions!.Select(radial => radial.Id == 61
                ? radial with { ParameterId = -1, SegmentFlags = FamilyRules.UnlockedSegmentFlag } : radial)],
        };
        var model = Model(free.Add(SyntheticFamily.Linear(70, 1, 12, [(5, 0, -1), (42, 0, 0)], [FamilyRules.LockedSegmentFlag],
            [108], [0.25])));

        var codes = AssertSame(Prepared(model), [(Width, 3), (Height, 2), (Radius, 0.25), (108, 0.25)],
            [(Width, 3), (Height, 2), (Radius, 0.25), (108, 0.2)]);

        Assert.Equal(["", "inconsistent"], codes);
    }

    // Where the relations put both ends of the side as well (a length to its upper end), the angle has only to agree with them.
    [SkippableFact]
    public void ALabelledAngleOfASlantedSideHeldByALengthIsComputedAsInCSharp()
    {
        var codes = AssertSame(Prepared(Model(FamilyModelBuilderTests.SlopedTrapezoid(Depth, FamilyRules.LockedSegmentFlag, 5,
                length: true, parameter: 103))),
            [(Width, 4), (Height, 2), (Depth, 1), (103, Math.Atan(2))], [(Width, 4), (Height, 2), (Depth, 1), (103, Math.PI - Math.Atan(2))],
            [(Width, 4), (Height, 2), (Depth, 1), (103, Math.Atan(1))]);

        Assert.Equal(["", "inconsistent", "inconsistent"], codes);
    }

    // A thickness places a leaning side after the relations: the page places it as C# does, and refuses the same type. The third
    // type runs the side it is measured from the other way.
    [SkippableFact]
    public void AThicknessAcrossLeaningSidesIsComputedAsInCSharp()
    {
        (long, double)[] Type(double width, double depth) => [(FamilySheetThicknessTests.Width, width),
            (FamilySheetThicknessTests.Height, 2), (FamilySheetThicknessTests.Depth, depth)];
        var codes = AssertSame(Prepared(Model(FamilySheetThicknessTests.Sheet())), Type(4, 1), Type(3, 2), Type(3, -1));

        Assert.Equal(["", "", "inconsistent"], codes);
    }

    // A second thickness that puts the same side elsewhere cannot hold with the first.
    [SkippableFact]
    public void ASecondThicknessThatPutsTheSideElsewhereIsRefusedAsInCSharp()
    {
        var model = Model(FamilySheetThicknessTests.Sheet());
        var held = Assert.Single(model.Parallels);
        (long, double)[] type = [(FamilySheetThicknessTests.Width, 4), (FamilySheetThicknessTests.Height, 2), (FamilySheetThicknessTests.Depth, 1)];

        Assert.Equal([""], AssertSame(Prepared(model with { Parallels = [held, held] }), type));
        Assert.Equal(["inconsistent"], AssertSame(Prepared(model with { Parallels = [held, held with { Offset = 2 * held.Offset }] }), type));
    }

    // The place of a side along its normal is a sum of two coordinates against a point a plane keeps: the page eliminates it as
    // C# does. The third type puts the right side behind the left one.
    [SkippableFact]
    public void ALengthAlongTheNormalOfASlantedSideIsComputedAsInCSharp()
    {
        double root5 = FamilySlantedDimensionTests.Root5;
        (long, double)[] Type(double width, double depth, double distance) => [(FamilySlantedDimensionTests.Width, width),
            (FamilySlantedDimensionTests.Height, 2), (FamilySlantedDimensionTests.Depth, depth),
            (FamilySlantedDimensionTests.Distance, distance)];
        var codes = AssertSame(Prepared(Model(FamilySlantedDimensionTests.FromCentre())),
            Type(4, 2, 3 / root5), Type(3, 1, 2.5 / root5), Type(3, 1, -4 / root5));

        Assert.Equal(["", "", "degenerate-geometry"], codes);
    }
    // The point a dimension keeps on a plane moves with the plane across it, so a side measured from it follows a plane that a
    // type moves: the page eliminates it as C# does.
    [SkippableFact]
    public void ASideMeasuredFromAPlaneThatMovesIsComputedAsInCSharp()
    {
        (long, double)[] Type(double width) => [(FamilySlantedDimensionTests.Width, width), (FamilySlantedDimensionTests.Height, 2),
            (FamilySlantedDimensionTests.Depth, 1), (FamilySlantedDimensionTests.Distance, 0.5 / FamilySlantedDimensionTests.Root5)];
        var codes = AssertSame(Prepared(Model(FamilySlantedDimensionTests.FromThePlaneOfTheRightEdge())), Type(3), Type(4), Type(2));

        Assert.Equal(["", "", ""], codes);
    }
    // A weak angle that yields to the places of the ends of a side a dimension measures to is checked by the page as by C#: the
    // type that turns the side is refused.
    [SkippableFact]
    public void ASideThatTurnsFromWhereADimensionMeasuresToItIsRefusedAsInCSharp()
    {
        double distance = 2.5 / FamilySlantedDimensionTests.Root5;
        (long, double)[] Type(double width, double depth) => [(FamilySlantedDimensionTests.Width, width),
            (FamilySlantedDimensionTests.Height, 2), (FamilySlantedDimensionTests.Depth, depth),
            (FamilySlantedDimensionTests.Distance, distance)];
        var codes = AssertSame(Prepared(Model(FamilySlantedDimensionTests.TurnableSide())), Type(3, 1), Type(4, 2));

        Assert.Equal(["", "inconsistent"], codes);
    }
    // A tail that leans in a sketch no form uses is a place its neighbours put and is held at its slope as a side of a profile is:
    // the page eliminates it as C# does, and the type that moves the plane the tail is aligned to is refused as in C#.
    [SkippableFact]
    public void ATailOfAReferenceSketchIsComputedAsInCSharp()
    {
        (long, double)[] Type(double width, double offset) => [(FamilyReferenceSketchSlantTests.Width, width),
            (FamilyReferenceSketchSlantTests.Height, 2), (FamilyReferenceSketchSlantTests.Offset, offset)];
        var codes = AssertSame(Prepared(Model(FamilyReferenceSketchSlantTests.TailAlignedToAMovingPlane(FamilyReferenceSketchSlantTests.WithTail()))),
            Type(4, 0.5), Type(6, 0.5), Type(4, 0.75));

        Assert.Equal(["", "", "inconsistent"], codes);
    }

    // An arc of no whole quarters in the profile of a sweep is cut in the page as in C#, and a type that moves what only stands
    // where the file left it is refused there too.
    [SkippableFact]
    public void ArcsOfAnyTurnAndLooseTopsOfASweepAreComputedAsInCSharp()
    {
        double inside = 0.1 + 0.1 * Math.Cos(1.4);
        var arc = AssertSame(Prepared(SyntheticSweep.Built(SyntheticSweep.Rounded(1.4))),
            [(SyntheticSweep.Width, 2), (SyntheticSweep.Height, 2), (SyntheticSweep.Depth, 0.2)],
            [(SyntheticSweep.Width, 3), (SyntheticSweep.Height, 3), (SyntheticSweep.Depth, 0.2)]);
        var half = AssertSame(Prepared(SyntheticSweep.Built(SyntheticSweep.HalfHeld(1.4))),
            [(SyntheticSweep.Width, 2), (SyntheticSweep.Height, 3), (SyntheticSweep.Depth, 0.2), (SyntheticSweep.Offset, inside)],
            [(SyntheticSweep.Width, 2), (SyntheticSweep.Height, 3), (SyntheticSweep.Depth, 0.25), (SyntheticSweep.Offset, inside + 0.05)],
            [(SyntheticSweep.Width, 2), (SyntheticSweep.Height, 3), (SyntheticSweep.Depth, 0.25), (SyntheticSweep.Offset, inside)]);
        var top = AssertSame(Prepared(SyntheticSweep.Built(SyntheticSweep.LooseTop())),
            [(SyntheticSweep.Width, 3), (SyntheticSweep.Height, 4), (SyntheticSweep.Depth, 0.2), (SyntheticSweep.Offset, 1)],
            [(SyntheticSweep.Width, 3), (SyntheticSweep.Height, 4), (SyntheticSweep.Depth, 0.2), (SyntheticSweep.Offset, 2)]);

        double reach = 0.15 + Math.Sqrt(0.05 * 0.05 + 0.125 * 0.125);
        var bulge = AssertSame(Prepared(SyntheticSweep.Built(SyntheticSweep.Bulged())),
            [(SyntheticSweep.Width, 2 * reach + 0.01), (SyntheticSweep.Height, 2), (SyntheticSweep.Depth, 0.2)],
            [(SyntheticSweep.Width, 2 * reach - 0.01), (SyntheticSweep.Height, 2), (SyntheticSweep.Depth, 0.2)]);

        Assert.Equal(["", ""], arc);
        Assert.Equal(["", "", "inconsistent"], half);
        Assert.Equal(["", "degenerate-geometry"], bulge);
        Assert.Equal(["", "unverified-anchor"], top);
    }

    // A profile that runs to the middle of its ring touches itself as the file has it in the page as in C#, and a type that overlaps
    // the legs or brings them together where the file keeps them apart is refused there too.
    [SkippableFact]
    public void LegsThatTouchWhereTheFileHasThemTouchAreComputedAsInCSharp()
    {
        var touching = AssertSame(Prepared(SyntheticSweep.Built(FamilyGroupedSweepTests.Touching())),
            [(SyntheticSweep.Width, 0.4), (SyntheticSweep.Height, 2), (SyntheticSweep.Depth, 0.2)],
            [(SyntheticSweep.Width, 0.5), (SyntheticSweep.Height, 2), (SyntheticSweep.Depth, 0.2)],
            [(SyntheticSweep.Width, 0.4), (SyntheticSweep.Height, 2), (SyntheticSweep.Depth, 0.25)]);
        var apart = AssertSame(Prepared(SyntheticSweep.Built(SyntheticSweep.Frame())),
            [(SyntheticSweep.Width, 3), (SyntheticSweep.Height, 4), (SyntheticSweep.Depth, 0.3)],
            [(SyntheticSweep.Width, 0.6), (SyntheticSweep.Height, 4), (SyntheticSweep.Depth, 0.3)]);

        Assert.Equal(["", "", "degenerate-geometry"], touching);
        Assert.Equal(["", "degenerate-geometry"], apart);
    }

    // An arc of a path cut into segments is two legs in the page as in C#, and a type that turns it past the largest angle is refused there too.
    [SkippableFact]
    public void AnArcOfAPathCutIntoSegmentsIsComputedAsInCSharp()
    {
        var model = SyntheticSweep.Oriented(2, new FamilyStep(0, 1), 1);
        model = model with { Sweeps = [model.Sweeps[0] with { MaxSegment = 1.2 }] };
        var same = AssertSame(Prepared(model),
            [(SyntheticSweep.Bend, 0.6), (SyntheticSweep.SweepAngle, 1)],
            [(SyntheticSweep.Bend, 0.8), (SyntheticSweep.SweepAngle, 0.9)],
            [(SyntheticSweep.Bend, 0.6), (SyntheticSweep.SweepAngle, 1.3)]);

        Assert.Equal(["", "", "degenerate-geometry"], same);
    }

    [SkippableFact]
    public void SlantedSidesOfASweepAreComputedAsInCSharp()
    {
        foreach (var records in new[] { SyntheticSweep.SlantedSide(), SyntheticSweep.Chamfered() })
        {
            var codes = AssertSame(Prepared(SyntheticSweep.Built(records)),
                [(SyntheticSweep.Width, 3), (SyntheticSweep.Height, 4), (SyntheticSweep.Depth, 0.3)]);

            Assert.Equal([""], codes);
        }
    }

    // A leg of the path along no axis, rounded by an arc tangent to it, is swept in the page as in C#, and so are the types it
    // refuses: the radius that leaves a leg no length or none, an end that runs the leg the other way or has it no length.
    [SkippableTheory]
    [InlineData(45, 1, false)]
    [InlineData(45, -1, true)]
    [InlineData(100, 1, true)]
    [InlineData(20, -1, false)]
    [InlineData(135, 1, false)]
    public void ALegAlongNoAxisIsComputedAsInCSharp(double degrees, int sign, bool slantedFirst)
    {
        var (model, saved) = FamilySlantedLegTests.Family(degrees, sign, slantedFirst, Width, Height);
        double corner = -1, end = saved[1].Value;
        var codes = AssertSame(Prepared(model),
            saved,
            [(Width, 0.2), (Height, end)],
            [(Width, 0.3), (Height, corner + 1.5 * (end - corner))],
            [(Width, 0.3), (Height, corner - (end - corner))],
            [(Width, 0.3), (Height, corner)],
            [(Width, 6), (Height, end)],
            [(Width, 0), (Height, end)]);

        Assert.Equal(["", "", ""], codes[..3]);
        Assert.All(codes[3..], code => Assert.NotEqual("", code));
    }

    // The same read from records, behind a mitre: the end moves with the plane that holds it and the arc with its radius, the
    // radius that leaves the leg no length is refused.
    [SkippableFact]
    public void ALegAlongNoAxisReadFromRecordsIsComputedAsInCSharp()
    {
        (long, double)[] Type(double width, double radius) => [(Width, width), (Height, 2), (Depth, 0.2), (Tilt, radius)];
        var codes = AssertSame(Prepared(SyntheticSweep.Built(FamilySlantedLegRecordTests.Records())),
            Type(2, 0.4), Type(3, 0.4), Type(3.5, 0.15), Type(2, 3), Type(0.2, 0.4));

        Assert.Equal(["", "", "", "degenerate-geometry", "degenerate-geometry"], codes);
    }

    // A guide triangle whose two sides are held at one angle, a few bits apart in the file, to the plane a label moves: the page
    // eliminates its relations as C# does, and the type its width label does not hold is refused as in C#.
    [SkippableFact]
    public void AGuideTriangleIsComputedAsInCSharp()
    {
        (long, double)[] Type(double offset, double width) => [(FamilyReferenceSketchSlantTests.Width, 3),
            (FamilyReferenceSketchSlantTests.Height, 2), (FamilyGuideSketchTests.Offset, offset), (FamilyGuideSketchTests.GuideWidth, width)];
        var guide = AssertSame(Prepared(Model(FamilyGuideSketchTests.WithGuide(Math.PI / 3 + 9e-15))), Type(1.5, 1), Type(2.5, 1.8));
        var conflicting = AssertSame(Prepared(Model(FamilyGuideSketchTests.WithConflictingWidth())), Type(1.5, 1), Type(1, 1));

        // The guide line only looks at what an unlocked width places.
        double saved = 1.5 * Math.Tan(Math.PI / 3) + 1;
        var agreeing = AssertSame(Prepared(Model(FamilyGuideSketchTests.WithAgreeingGuide())), Type(saved, 1), Type(saved + 1, 1), Type(0.25, 1));

        Assert.Equal(["", ""], guide);
        Assert.Equal(["inconsistent", ""], conflicting);
        Assert.Equal(["", "inconsistent", "inconsistent"], agreeing);
    }

    // The guides are looked at once, on the solution chosen without them (never on the retry that places an end of an arc along its
    // line), and move nothing that an arc or a group that stays rests on: the page agrees.
    [SkippableFact]
    public void TheGuidesAreLookedAtOnTheChosenSolutionAsInCSharp()
    {
        var empty = Array.Empty<(long, double)>();
        var onALine = AssertSame(Prepared(FamilyGuideSolverTests.ArcEndOnALine(guide: 1)), empty);
        var agreeing = AssertSame(Prepared(FamilyGuideSolverTests.ArcEndOnALine(guide: 2)), empty);
        (long, double)[] Type(double plane) => [(FamilyGuideSolverTests.Label, plane)];
        var direct = AssertSame(Prepared(FamilyGuideSolverTests.TiedToAPlane(verified: false, throughALooseOne: false)), Type(1), Type(2));
        var through = AssertSame(Prepared(FamilyGuideSolverTests.TiedToAPlane(verified: false, throughALooseOne: true)), Type(1), Type(2));
        var held = AssertSame(Prepared(FamilyGuideSolverTests.TiedToAPlane(verified: true, throughALooseOne: false)), Type(1), Type(2));
        var shared = AssertSame(Prepared(FamilyGuideSolverTests.SharedByALooseOne(looseFirst: false)), Type(1), Type(2));
        var rested = AssertSame(Prepared(FamilyGuideFitTests.RadiusOnAGuidedCoordinate()),
            [(FamilyGuideSolverTests.Label, 8), (Width, 5)], [(FamilyGuideSolverTests.Label, 8), (Width, 7)]);

        Assert.Equal(["inconsistent"], onALine);
        Assert.Equal([""], agreeing);
        Assert.Equal(["", "inconsistent"], direct);
        Assert.Equal(["", "inconsistent"], through);
        Assert.Equal(["", "inconsistent"], held);
        Assert.Equal(["", ""], shared);
        Assert.Equal(["", "inconsistent"], rested);
    }

    // A sweep along the edges of a cap is the model of any other path: the page is given where the cap and the lines are as
    // variables and relations, and moves it as the extrusion moves.
    [SkippableFact]
    public void ASweepOnTheEdgesOfACapIsComputedAsInCSharp()
    {
        foreach (var (end, beyond, saved, other) in new[] { (true, false, 0.5, 0.9), (false, true, 0.5, 0.8) })
        {
            var codes = AssertSame(Prepared(SyntheticSweep.Built(SyntheticCapPath.Records(end, beyond, saved))),
                [(SyntheticSweep.Width, 3), (SyntheticSweep.Height, 4), (SyntheticSweep.Depth, 0.3), (SyntheticCapPath.Distance, saved)],
                [(SyntheticSweep.Width, 5), (SyntheticSweep.Height, 3), (SyntheticSweep.Depth, 0.3), (SyntheticCapPath.Distance, other)]);

            Assert.Equal(["", ""], codes);
        }
    }

    // A type that swaps the caps of the extrusion the path is picked from is refused by the sweep, in the page as in C#, also
    // where the extrusion itself is not drawn (its own check would refuse the type otherwise).
    [SkippableFact]
    public void ATypeThatSwapsTheCapsOfAPathOfPickedEdgesIsRefusedAsInCSharp()
    {
        foreach (var (end, beyond, saved, swapped) in new[] { (true, false, 0.5, -0.2), (false, true, 0.5, -0.1) })
        {
            var model = SyntheticSweep.Built(SyntheticCapPath.Records(end, beyond, saved)) with { Extrusions = [] };
            long[] ids = [SyntheticSweep.Width, SyntheticSweep.Height, SyntheticSweep.Depth, SyntheticCapPath.Distance];
            (long, double)[] Type(double distance) => [.. ids.Zip([3.0, 4.0, 0.3, distance], (id, value) => (id, value))];

            var codes = AssertSame(Prepared(model), Type(saved), Type(swapped), Type(0));

            Assert.Equal(["", "degenerate-geometry", "degenerate-geometry"], codes);
        }
    }

    // A face of a loaded profile the host drives stands where the profile puts it (0.2 from the plane it is dimensioned to): a type
    // that gives the dimension another length is refused, on the page as in C#.
    [SkippableFact]
    public void AFaceOfALoadedProfileTheHostDrivesIsComputedAsInCSharp()
    {
        var rectangle = SyntheticLoadedProfile.Rectangle() with
        {
            Sides = new Dictionary<int, FamilySideFace> { [1] = new(42, 61) },
        };
        var records = SyntheticLoadedProfile.Swept(rectangle)
            .Add(SyntheticFamily.Linear(40, 0, 12, [(2, 0, -1), (SyntheticSweep.Sweep, 1, -1)], [1], [Offset], [0.2]));

        var codes = AssertSame(Prepared(SyntheticSweep.Built(records)),
            [(SyntheticSweep.Width, 3), (SyntheticSweep.Height, 4), (SyntheticSweep.Depth, 0.2), (Offset, 0.2)],
            [(SyntheticSweep.Width, 5), (SyntheticSweep.Height, 3), (SyntheticSweep.Depth, 0.2), (Offset, 0.25)]);

        Assert.Equal(["", "inconsistent"], codes);
    }

    // The page needs nothing of a form no type draws but its relations.
    [SkippableFact]
    public void WhatAFormNoTypeDrawsTiesIsComputedAsInCSharp()
    {
        var codes = AssertSame(Prepared(Model(FamilyUnseenFormTests.With(right: null))),
            [(Width, 3), (Height, 2)], [(Width, 4), (Height, 5)], [(Width, 0), (Height, 2)], [(Width, 3)]);

        Assert.Equal(["", "", "degenerate-geometry", "underdetermined"], codes);
    }

    [SkippableFact]
    public void ASegmentSavedWithoutALengthIsComputedAsInCSharp()
    {
        const long Apron = 106;
        var codes = AssertSame(Prepared(Model(SyntheticFamily.Apron(Apron, -1))),
            [(Width, 3), (Height, 2), (Apron, 0.5)], [(Width, 3), (Height, 2), (Apron, 0)], [(Width, 3), (Height, 2), (Apron, -0.5)]);

        Assert.Equal(["", "", "degenerate-geometry"], codes);
    }

    // An equality of locked segments holds what it measures, as every locked length does.
    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALockedEqualityIsComputedAsInCSharp(bool rightLocked)
    {
        var codes = AssertSame(Prepared(Model(SyntheticFamily.LockedEquality(rightLocked))), [(Width, 3), (Height, 2)], [(Width, 4), (Height, 2)], [(Width, 3), (Height, 5)]);

        Assert.Equal(["", "inconsistent", ""], codes);
    }

    [SkippableFact]
    public void AMaterialAndAVisibilityParameterActAsInCSharp()
    {
        var model = Model(SyntheticFamily.Leaf());
        model = model with { Extrusions = [model.Extrusions[0] with { MaterialParameterId = Finish, VisibilityParameterId = Visible }] };

        var codes = AssertSame(Prepared(model),
            [(Width, 3), (Height, 2), (Finish, 7), (Visible, 1)], [(Width, 3), (Height, 2), (Finish, 1234), (Visible, 1)],
            [(Width, 3), (Height, 2), (Visible, 0)], [(Width, 3), (Height, 2), (Finish, 7)], [(Width, 3), (Height, 2), (Visible, 1)]);

        Assert.Equal(["", "", "", "underdetermined", "underdetermined"], codes);
    }

    [SkippableFact]
    public void AnAlignedArcStaysInTheDiscPlaneOnThePageAndInCSharp()
    {
        var disc = SyntheticArcs.Disc();
        var aligned = disc with
        {
            Lines = [.. disc.Lines, SyntheticArcs.Arc(166, 160, [0, 0, 0], 1, 0, Math.PI / 2)],
            Constraints = [.. disc.Constraints, new(160, "VarSketchArcEndAngleConstrObj")],
            ArcEndAngles = [.. disc.ArcEndAngles!, new(160, 166, 0)],
            AngularDimensions = [new(193, [new(166, 0, 0), new(166, 0, 1)], -1, Math.PI / 2, 12, 1, false)],
            ArcAlignments = [new(195, new(41, 0, -1), new(166, 0, -1), 14)],
        };
        foreach (bool lockStart in new[] { true, false })
        {
            var measured = aligned.Add(SyntheticFamily.Linear(196, 2, 8, [(166, 0, 1), (8, 0, -1)], [0], [Offset], [2]));
            if (lockStart) measured = measured.Add(SyntheticFamily.Alignment(197, 2, (7, 0, -1), (166, 0, 0)));
            var codes = AssertSame(Prepared(Model(measured)), [(Height, 2), (Diameter, 2), (Offset, 2)],
                [(Height, 3), (Diameter, 2), (Offset, 2)], [(Height, 3), (Diameter, 2), (Offset, 3)]);
            Assert.Equal(["", "inconsistent", ""], codes);
        }
    }

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void EvenASmallWitnessMoveInvalidatesAReusedMeasurement(bool rounded)
    {
        var leaf = Model(SyntheticFamily.Leaf());
        int witness = leaf.Variables.Count;
        var model = leaf with
        {
            Variables = [.. leaf.Variables, new(rounded ? Math.BitIncrement(1) : 1, false)],
            Equations = [.. leaf.Equations, new([new(witness, 1)], Offset, 1, 0, 300)],
            Measured = [new([witness], new("underdetermined", "measured parameter 200"))],
        };
        // Height is the formula result from the saved one-foot measurement. Re-evaluating after the small move would give 33 ft.
        var prepared = ElementMeshes.WithMeasurementBaseline(Prepared(model), new Dictionary<long, double>
        {
            [Width] = 3, [Height] = 1, [Offset] = 1,
        });
        Assert.Equal(["", "", "underdetermined", "underdetermined"], AssertSame(prepared,
            [(Width, 3), (Height, 1), (Offset, 1)],
            [(Width, 4), (Height, 1), (Offset, 1)],
            [(Width, 3), (Height, 1), (Offset, 1 + Math.ScaleB(1, -21))],
            [(Width, 3), (Height, 1), (Offset, 1 + Math.ScaleB(1, -19))]));
    }

    // Two slanted sides at a right angle keep the directions they are drawn at, on the page as in C#, and take no other length.
    [SkippableFact]
    public void ARightAngleBetweenSlantedSidesHoldsThemOnThePageAndInCSharp()
    {
        var codes = AssertSame(Prepared(Model(FamilyModelBuilderTests.RightAngleRoof())),
            [(Width, 3), (Height, 2)], [(Width, 4), (Height, 2)], [(Width, 1), (Height, 2)]);

        Assert.Equal(["", "unverified-anchor", "unverified-anchor"], codes);
        Assert.Equal(["", "", ""], AssertSame(Prepared(Model(FamilyModelBuilderTests.RigidRoof())),
            [(Width, 3), (Height, 2)], [(Width, 4), (Height, 2)], [(Width, 1), (Height, 2)]));
    }

    [SkippableFact]
    public void ThreeReferenceRadiiShareTheTotalInEitherOrder()
    {
        foreach (int[] ids in new int[][] { [166, 167, 168], [168, 167, 166] })
        {
            var chain = SyntheticArcs.Disc();
            double x = 0;
            for (int i = 0; i < ids.Length; i++)
            {
                int id = ids[i];
                double radius = (i + 1) * 0.25;
                chain = chain with
                {
                    Lines = [.. chain.Lines, SyntheticArcs.Arc(id, 160, [x, 0, 0], radius, 0, Math.PI / 2)],
                    Constraints = [.. chain.Constraints, new(160, "VarSketchArcEndAngleConstrObj")],
                    ArcEndAngles = [.. chain.ArcEndAngles!, new(160, id, 0)],
                    AngularDimensions = [.. chain.AngularDimensions ?? [],
                        new(180 + i, [new(id, 0, 0), new(id, 0, 1)], -1, Math.PI / 2, 12, 1, false)],
                    Dimensions = [.. chain.Dimensions,
                        SyntheticFamily.Alignment(190 + i, 0, i == 0 ? (1, 0, -1) : (ids[i - 1], 0, 0), (id, 1, -1)),
                        SyntheticFamily.Alignment(200 + i, 1, (4, 0, -1), (id, 1, -1))],
                };
                x += radius;
            }
            var model = Model(chain.Add(SyntheticFamily.Linear(210, 0, 8, [(1, 0, -1), (ids[2], 0, 0)], [0], [Width], [x])));
            var codes = AssertSame(Prepared(model), [(Height, 2), (Diameter, 2), (Width, 1.125)],
                [(Height, 2), (Diameter, 2), (Width, 0)]);
            Assert.Equal(["", "inconsistent"], codes);
            var solution = FamilySolver.Solve(model, new Dictionary<long, double> { [Height] = 2, [Diameter] = 2, [Width] = 1.125 });
            var radii = model.ArcEnds.Where(end => ids.Contains(end.SourceElementId)).Select(end => end.Radius).Distinct()
                .Select(index => solution.Positions![index]).ToArray();
            Assert.Equal(3, radii.Length);
            Assert.All(radii, radius => Assert.True(radius > 0));
            Assert.Equal(1.125, radii.Sum(), 1e-12);
        }
    }

    [SkippableFact]
    public void CoupledReferenceRadiiMustBothBePositiveOnThePageAndInCSharp()
    {
        // The held ends point outwards from centres one foot apart, so their distance is 1 + r1 + r2.
        var disc = Model(SyntheticArcs.Disc());
        int left = disc.Variables.Count, right = left + 1, r1 = left + 2, r2 = left + 3, zero = left + 4, one = left + 5;
        var model = disc with
        {
            Variables = [.. disc.Variables, new(-0.5, false), new(1.5, false), new(0.5, false), new(0.5, false), new(0, true), new(1, true)],
            Equations = [.. disc.Equations,
                new([new(left, 1), new(r1, 1)], null, 1, 0, 166),
                new([new(right, 1), new(r2, -1)], null, 1, 1, 167),
                new([new(right, 1), new(left, -1)], Width, 1, 0, 168)],
            ArcEnds = [.. disc.ArcEnds, new(left, zero, zero, zero, r1, Math.PI, 166), new(right, zero, one, zero, r2, 0, 167)],
        };
        var codes = AssertSame(Prepared(model), [(Height, 2), (Diameter, 2), (Width, 0.75)],
            [(Height, 2), (Diameter, 2), (Width, 1)], [(Height, 2), (Diameter, 2), (Width, 1.25)]);
        Assert.Equal(["inconsistent", "inconsistent", ""], codes);

        var solution = FamilySolver.Solve(model, new Dictionary<long, double> { [Height] = 2, [Diameter] = 2, [Width] = 1.25 });
        Assert.True(solution.Positions![r1] > 0 && solution.Positions[r2] > 0);
        Assert.Equal(0.25, solution.Positions[r1] + solution.Positions[r2], 1e-12);
    }

    [SkippableFact]
    public void ArcsAreComputedAsInCSharp()
    {
        var disc = AssertSame(Prepared(Model(SyntheticArcs.Disc())),
            [(Height, 2), (Diameter, 2)], [(Height, 3), (Diameter, 5)], [(Height, 2), (Diameter, 0)], [(Height, -1), (Diameter, 2)]);
        var rounded = AssertSame(Prepared(Model(SyntheticArcs.RoundedLeaf())),
            [(Width, 3), (Height, 2), (Radius, 0.25)], [(Width, 4), (Height, 1), (Radius, 0.4)],
            [(Width, 3), (Height, 2), (Radius, 0.6)], [(Width, 0.4), (Height, 2), (Radius, 0.25)]);

        Assert.Equal(["", "", "degenerate-geometry", "degenerate-geometry"], disc);
        Assert.Equal(["", "", "degenerate-geometry", "degenerate-geometry"], rounded);
    }

    // Half of an ellipse in the profile of an extrusion has a semi-axis of its own along each axis of the plane: the page cuts
    // it as C# does, and refuses the type whose semi-axis is no length, or whose ellipse the sketch does not wholly hold moves.
    [SkippableFact]
    public void ExtrusionsOfEllipsesAreComputedAsInCSharp()
    {
        var ellipsed = AssertSame(Prepared(Model(SyntheticArcs.EllipsedLeaf())),
            [(Width, 3), (Height, 2), (Radius, 0.6)], [(Width, 4), (Height, 1), (Radius, 0.9)],
            [(Width, 3), (Height, 2), (Radius, 0)], [(Width, 3), (Height, -1), (Radius, 0.6)]);
        var kept = AssertSame(Prepared(Model(SyntheticArcs.EllipsedLeaf([2, 5]))),
            [(Width, 3), (Height, 2), (Radius, 0.6)], [(Width, 3), (Height, 2), (Radius, 0.9)]);

        var placed = AssertSame(Prepared(Model(SyntheticArcs.PlacedEllipse())),
            [(Width, 3), (Height, 2), (Radius, 0.6)], [(Width, 3), (Height, 2), (Radius, 0.9)]);

        // A semi-axis that no relation places is no length the page may guess.
        var model = Model(SyntheticArcs.EllipsedLeaf());
        var extrusion = model.Extrusions[0];
        FamilyArcSegment? Unplaced(FamilyArcSegment? arc) => arc is { RadiusV: not null } ? arc.Value with { RadiusV = model.Variables.Count } : arc;
        var loose = AssertSame(Prepared(model with
        {
            Variables = [.. model.Variables, new FamilyVariable(0.5, false)],
            Extrusions = [extrusion with { Arcs = [[.. extrusion.Arcs![0].Select(Unplaced)]] }],
        }), [(Width, 3), (Height, 2), (Radius, 0.6)]);

        Assert.Equal(["", "", "degenerate-geometry", "degenerate-geometry"], ellipsed);
        Assert.Equal(["", "inconsistent"], kept);
        Assert.Equal(["", ""], placed);
        Assert.Equal(["underdetermined"], loose);
    }

    // A whole ellipse the file stores as two halves is computed as the halves of an ellipse are, and a turn the sketch does not
    // hold moves it in the type that changes a semi-axis: refused.
    [SkippableFact]
    public void AWholeEllipseOfTwoHalvesIsComputedAsInCSharp()
    {
        var held = AssertSame(Prepared(Model(SyntheticArcs.ClosedEllipse())),
            [(Width, 3), (Height, 2), (Radius, 1.5)], [(Width, 3), (Height, 2), (Radius, 2.5)], [(Width, 3), (Height, 2), (Radius, 0)]);
        var free = AssertSame(Prepared(Model(SyntheticArcs.ClosedEllipse(0))),
            [(Width, 3), (Height, 2), (Radius, 1.5)], [(Width, 3), (Height, 2), (Radius, 2.5)]);

        Assert.Equal(["", "", "degenerate-geometry"], held);
        Assert.Equal(["", "inconsistent"], free);
    }

    // A plate whose corner (3, 4) is the end of an arc about (0, 0) of the radius of the parameter, cut by the line the height
    // holds; the point 7 is half a foot along from it. The third type is one whose circle misses the line, the fourth one whose end
    // the sketch holds at its angle.
    [SkippableFact]
    public void AnEndOfAnArcOnItsCircleIsPlacedAsInCSharp()
    {
        FamilyVariable[] variables =
            [new(0, true), new(0, true), new(1, false), new(-0.8, false), new(0.6, false), new(0, true), new(0.1, true), new(-0.3, false)];
        FamilyModel Plate(double? angle) => new(variables,
            [new([new(2, 1)], Radius, 1, 0, 70), new([new(4, 1)], Height, 1, 0, 71), new([new(7, 1), new(3, -1)], null, 1, 0.5, 72)],
            [new FamilyExtrusion(50, [[new(0, 1, -1), new(7, 1, -1), new(3, 4, -1)]], 2, 5, 6, new Dictionary<FamilyFaceKey, int>(),
                null, null)])
        { ArcEnds = [new(3, 4, 0, 1, 2, angle, 60)] };

        var cut = AssertSame(Prepared(Plate(null)), [(Radius, 1), (Height, 0.6)], [(Radius, 1.3), (Height, 0.6)],
            [(Radius, 0.5), (Height, 0.6)]);
        var held = AssertSame(Prepared(Plate(Math.Atan2(0.6, -0.8)) with { Equations = Plate(null).Equations.Where(e => e.SourceElementId != 71).ToList() }),
            [(Radius, 1)], [(Radius, 2)]);

        Assert.Equal(["", "", "inconsistent"], cut);
        Assert.Equal(["", ""], held);
    }

    // The same plate with the end only a slanted line holds (u + v = 1.4), which the circle meets twice: on the side of the line the
    // saved end is on, the third type with a circle that does not reach the line, the fourth with the end saved between the meetings.
    [SkippableFact]
    public void AnEndOnASlantedLineIsPlacedAsInCSharp()
    {
        FamilyModel Plate(double storedU, double storedV) => new(
            [new(0, true), new(0, true), new(1, false), new(storedU, false), new(storedV, false), new(0, true), new(0.1, true),
                new(storedU + 0.5, false)],
            [new([new(2, 1)], Radius, 1, 0, 70), new([new(3, 1), new(4, 1)], null, 1, 1.4, 71), new([new(7, 1), new(3, -1)], null, 1, 0.5, 72)],
            [new FamilyExtrusion(50, [[new(0, 1, -1), new(7, 1, -1), new(3, 4, -1)]], 2, 5, 6, new Dictionary<FamilyFaceKey, int>(),
                null, null)])
        { ArcEnds = [new(3, 4, 0, 1, 2, null, 60)] };

        var near = AssertSame(Prepared(Plate(0.8, 0.6)), [(Radius, 1)], [(Radius, 1.3)], [(Radius, 0.5)]);
        var other = AssertSame(Prepared(Plate(0.6, 0.8)), [(Radius, 1.3)]);
        var midway = AssertSame(Prepared(Plate(0.7, 0.7)), [(Radius, 1.3)]);
        // The centre moves with the second parameter and the line with it: the end keeps the side it has from the centre.
        var plate = Plate(0.8, 0.6);
        var moved = AssertSame(Prepared(plate with
        {
            Variables = [new(0, false), .. plate.Variables.Skip(1)],
            Equations = [.. plate.Equations.Where(equation => equation.SourceElementId != 71), new([new(0, 1)], Height, 1, 0, 73),
                new([new(3, 1), new(4, 1), new(0, -1)], null, 1, 1.4, 71)],
        }), [(Radius, 1), (Height, 0)], [(Radius, 1), (Height, 0.3)]);

        Assert.Equal(["", "", "inconsistent"], near);
        Assert.Equal([""], other);
        Assert.Equal(["underdetermined"], midway);
        Assert.Equal(["", ""], moved);
    }

    // A plate whose arc has the end (3, 4) at the height the parameter gives and the centre (0, 1) with the V that no relation
    // places: the circle through the end does. The third type is one whose circle does not reach the end, the fourth one whose end
    // is saved level with the centre.
    [SkippableFact]
    public void ACentreThatTheCircleThroughItsEndPlacesIsPlacedAsInCSharp()
    {
        FamilyModel Plate(double storedCentreV) => new(
            [new(0, true), new(storedCentreV, false), new(1, false), new(0.8, true), new(0.6, false), new(0, true), new(0.1, true)],
            [new([new(2, 1)], Radius, 1, 0, 70), new([new(4, 1)], Height, 1, 0, 71)],
            [new FamilyExtrusion(50, [[new(0, 1, -1), new(3, 4, -1), new(3, 1, -1)]], 2, 5, 6, new Dictionary<FamilyFaceKey, int>(),
                null, null)])
        { ArcEnds = [new(3, 4, 0, 1, 2, null, 60)] };

        var below = AssertSame(Prepared(Plate(0)), [(Radius, 1), (Height, 0.6)], [(Radius, 1.3), (Height, 0.6)],
            [(Radius, 0.5), (Height, 0.6)]);
        var level = AssertSame(Prepared(Plate(0.6)), [(Radius, 1), (Height, 0.6)]);

        Assert.Equal(["", "", "underdetermined"], below);
        Assert.Equal(["underdetermined"], level);

        // A centre that a weak relation holds is left to it, though another arc's centre is placed by its circle.
        FamilyModel Pair() => new(
            [new(0, true), new(1.2, false), new(1, false), new(0.8, true), new(0.6, false), new(0, true), new(0.1, true),
                new(5, true), new(0, false), new(1, false), new(5.8, true), new(0.6, false), new(0, true), new(0.1, true)],
            [new([new(2, 1)], Radius, 1, 0, 70), new([new(4, 1)], Height, 1, 0, 71), new([new(9, 1)], Radius, 1, 0, 72),
                new([new(11, 1)], Height, 1, 0, 73), new([new(1, 1)], null, 1, 1.2, 74, IsWeak: true)],
            [new FamilyExtrusion(50, [[new(0, 1, -1), new(3, 4, -1), new(3, 1, -1)]], 2, 5, 6, new Dictionary<FamilyFaceKey, int>(),
                null, null),
             new FamilyExtrusion(51, [[new(7, 8, -1), new(10, 11, -1), new(10, 8, -1)]], 2, 12, 13, new Dictionary<FamilyFaceKey, int>(),
                null, null)])
        { ArcEnds = [new(3, 4, 0, 1, 2, null, 60), new(10, 11, 7, 8, 9, null, 61)] };

        Assert.Equal(["", "underdetermined"], AssertSame(Prepared(Pair()), [(Radius, 1), (Height, 0.6)], [(Radius, 1.3), (Height, 0.6)]));
    }

    // An arc of the plate has both ends placed and a centre U that a relation places; nothing places its V or its radius, so the
    // model keeps the shape it has as saved. Where the ends leave that circle, the shapes it keeps contradict them, and the circle
    // through both ends about the centre U is the one. The third type has ends level across V, which leave the centre anywhere
    // along it, so that it stays refused.
    [SkippableFact]
    public void ACircleThroughTwoEndsAboutAPlacedCentreCoordinateIsPlacedAsInCSharp()
    {
        FamilyModel Plate() => new(
            [new(0, true), new(0, false), new(3, false), new(3, true), new(0, true), new(0, false), new(3, false), new(0, true),
                new(0.1, true)],
            [new([new(5, 1)], Height, 1, 0, 70), new([new(6, 1)], Radius, 1, 0, 71),
                new([new(2, 1)], null, 1, 3, 60, IsWeak: true, KeepsShape: true),
                new([new(0, 1), new(3, -1)], null, 1, -3, 60, IsWeak: true, KeepsShape: true),
                new([new(0, 1), new(5, -1)], null, 1, 0, 60, IsWeak: true, KeepsShape: true),
                new([new(1, 1), new(4, -1)], null, 1, 0, 60, IsWeak: true, KeepsShape: true),
                new([new(1, 1), new(6, -1)], null, 1, -3, 60, IsWeak: true, KeepsShape: true)],
            [new FamilyExtrusion(50, [[new(0, 1, -1), new(3, 4, -1), new(5, 6, -1)]], 2, 7, 8, new Dictionary<FamilyFaceKey, int>(),
                null, null)])
        { ArcEnds = [new(3, 4, 0, 1, 2, null, 60), new(5, 6, 0, 1, 2, null, 60)] };

        var codes = AssertSame(Prepared(Plate()), [(Height, 0), (Radius, 3)], [(Height, 3), (Radius, 3)], [(Height, 2), (Radius, 0)],
            [(Height, 6), (Radius, -1)]);

        // The last type puts the centre on the other side of the chord than the saved one: the circle would run the other way round.
        Assert.Equal(["", "", "inconsistent", "inconsistent"], codes);

        // The circle about (0, 0) through (3, 0) and (3, 3): its centre V is 1.5 and its radius the distance to either end.
        var solved = FamilySolver.Solve(Plate(), new Dictionary<long, double> { [Height] = 3, [Radius] = 3 });
        Assert.Null(solved.Refusal);
        Assert.Equal(1.5, solved.Positions![1], 9);
        Assert.Equal(Math.Sqrt(11.25), solved.Positions![2], 9);
    }

    // Two ends of arcs about (0, 0) share U, the upper one on u + v = 7 and V of the lower one that of a plane the height holds:
    // the circle through the lower end places U, whichever of the two is listed first.
    [SkippableTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void AKnownCoordinateOfAnotherEndComesBeforeASlantedLineAsInCSharp(bool reversed, bool unlocked)
    {
        FamilyVariable[] variables =
        [
            new(0, true), new(0, true), new(5, false), new(3, false), new(4, false), new(0, true), new(0.1, true), new(-4, false),
            new(-4, false),
        ];
        FamilyEquation[] equations =
        [
            new([new(2, 1)], Radius, 1, 0, 70),
            new([new(8, 1)], Height, -1, 0, 71),
            new([new(3, 1), new(4, 1)], null, 1, 7, 72),
            new([new(7, 1), new(8, -1)], null, 1, 0, 73) { IsWeak = unlocked },
        ];
        FamilyArcEnd[] ends = [new(3, 4, 0, 1, 2, null, 60), new(3, 7, 0, 1, 2, null, 61)];
        if (reversed) Array.Reverse(ends);
        var plate = new FamilyModel(variables, equations, [new FamilyExtrusion(50, [[new(0, 1, -1), new(3, 7, -1), new(3, 4, -1)]],
            2, 5, 6, new Dictionary<FamilyFaceKey, int>(), null, null)]) { ArcEnds = ends };

        // In the second type an unlocked dimension yields to the circle and the line, where a locked one contradicts them.
        Assert.Equal(["", unlocked ? "" : "inconsistent"], AssertSame(Prepared(plate), [(Radius, Math.Sqrt(37)), (Height, 1)],
            [(Radius, Math.Sqrt(37)), (Height, 2)]));
    }

    [SkippableTheory]
    [InlineData(3, 4)]
    [InlineData(4, 3)]
    public void AnArcEndOnANearlyHorizontalLineIsIndependentOfPivotOrder(int u, int v)
    {
        FamilyVariable[] variables = [new(0, true), new(10, true), new(1, true), default, default, new(0, true), new(0.1, true)];
        variables[u] = new(0.8, false);
        variables[v] = new(10.6, false);
        var plate = new FamilyModel(variables, [new([new(u, 0.00001), new(v, 1)], null, 1, 10.600008, 71)],
            [new FamilyExtrusion(50, [[new(0, 1, -1), new(u, 1, -1), new(u, v, -1)]], 2, 5, 6,
                new Dictionary<FamilyFaceKey, int>(), null, null)])
        { ArcEnds = [new(u, v, 0, 1, 2, null, 60)] };

        var solution = FamilySolver.Solve(plate, new Dictionary<long, double>());
        Assert.Null(solution.Refusal);
        Assert.Equal(0.8, solution.Positions![u], 1e-6);
        Assert.Equal(10.6, solution.Positions[v], 1e-6);
        Assert.Equal([""], AssertSame(Prepared(plate), [[]]));
    }

    [SkippableTheory]
    [InlineData(3, 4)]
    [InlineData(4, 3)]
    public void AnArcEndOnATangentIsIndependentOfPivotOrder(int u, int v)
    {
        FamilyVariable[] variables = [new(0, true), new(0, true), new(100, false), default, default, new(0, true), new(0.1, true)];
        variables[u] = new(60, false);
        variables[v] = new(80, false);
        var plate = new FamilyModel(variables, [new([new(2, 1)], Radius, 1, 0, 70), new([new(u, 0.75), new(v, 1)], null, 1, 125, 71)],
            [new FamilyExtrusion(50, [[new(0, 1, -1), new(u, 1, -1), new(u, v, -1)]], 2, 5, 6,
                new Dictionary<FamilyFaceKey, int>(), null, null)])
        { ArcEnds = [new(u, v, 0, 1, 2, null, 60)] };

        var solution = FamilySolver.Solve(plate, new Dictionary<long, double> { [Radius] = 100 });
        Assert.Null(solution.Refusal);
        Assert.Equal(60, solution.Positions![u], 1e-10);
        Assert.Equal(80, solution.Positions[v], 1e-10);
        // A slightly larger circle really does meet the line twice, equally far from the saved end.
        Assert.Equal(["", "underdetermined"], AssertSame(Prepared(plate), [(Radius, 100)], [(Radius, 100.00000001)]));
    }

    // Arcs of no whole quarters, whose ends lie where lines meet their circles: a plate cut by them, and a turn of a profile with one.
    [SkippableFact]
    public void ArcsOfAnyTurnAreComputedAsInCSharp()
    {
        var plate = AssertSame(Prepared(SyntheticArcs.Segment()), [(Radius, 1), (Height, 0.6)], [(Radius, 1.3), (Height, 0.6)],
            [(Radius, 1), (Height, 0.3)], [(Radius, 0.6), (Height, 0.6)], [(Radius, 0.5), (Height, 0.6)], [(Radius, 1), (Height, 0)]);
        var turned = AssertSame(Prepared(SyntheticRevolution.Domed()), [(Width, 1)], [(Width, 1.5)], [(Width, 0.5)], [(Width, 0.6)]);

        Assert.Equal(["", "", "", "", "inconsistent", "degenerate-geometry"], plate);
        Assert.Equal(["", "", "inconsistent", "degenerate-geometry"], turned);
    }

    // A revolution about an axis that leans is turned into the frame where it stands upright, solved there and turned back.
    [SkippableFact]
    public void ARevolutionAboutALeaningAxisIsComputedAsInCSharp() =>
        Assert.Equal([""], AssertSame(Prepared(SyntheticRevolution.Leaning(0.6)), [(Width, 1)]));

    // An arc measured by the angle between its ends puts them at half of it either side of the way it is drawn: a quarter turn, a
    // turn of more than half the circle and an angle that is no turn, both refused.
    [SkippableFact]
    public void AnArcMeasuredByItsAngleIsComputedAsInCSharp()
    {
        const long span = 106;
        foreach (bool flipped in new[] { false, true })
        {
            var codes = AssertSame(Prepared(Model(SyntheticArcs.SpanLeaf(flipped))), [(Width, 3), (Height, 2), (Radius, 1.6), (span, Math.PI / 2)],
                [(Width, 3), (Height, 2), (Radius, 1), (span, 4)], [(Width, 3), (Height, 2), (Radius, 1.6), (span, 0)],
                [(Width, 3), (Height, 2), (Radius, 1.6), (span, 7)], [(Width, 3), (Height, 2), (Radius, 1.6), (span, Math.PI)],
                [(Width, 3), (Height, 2), (Radius, 1.6), (span, Math.PI + 1e-10)],
                // An angle below a microradian still leaves the ends 0.005 ft apart at this radius.
                [(Width, 3), (Height, 2), (Radius, 10_000), (span, 5e-7)],
                [(Width, 3), (Height, 2), (Radius, 10_000), (span, 0)],
                [(Width, 3), (Height, 2), (Radius, 10_000), (span, -5e-7)],
                [(Width, 3), (Height, 2), (Radius, 10_000), (span, 1e-12)]);

            // Nothing shows the side of the circle Revit keeps the arc on from half a turn on.
            Assert.Equal(["", "inconsistent", "inconsistent", "inconsistent", "inconsistent", "inconsistent",
                "", "inconsistent", "inconsistent", "degenerate-geometry"], codes);
        }

        // An arc saved past half a turn keeps the side its ends are drawn on for every angle past half a turn.
        var major = AssertSame(Prepared(Model(SyntheticArcs.SpanLeaf(major: true))), [(Width, 3), (Height, 2), (Radius, 1.6), (span, 6)], [(Width, 3), (Height, 2), (Radius, 1.6), (span, 3)],
            [(Width, 3), (Height, 2), (Radius, 1.6), (span, Math.PI)], [(Width, 3), (Height, 2), (Radius, 1.6), (span, 2 * Math.PI)],
            [(Width, 3), (Height, 2), (Radius, 1.6), (span, 7)]);

        Assert.Equal(["", "inconsistent", "inconsistent", "inconsistent", "inconsistent"], major);
    }

    // An arc of any turn the sketch holds at one end or both, with no radius and no centre of their own: with both ends held the
    // circle is the one they make, and with one held it is the one through the two ends that has the held direction at it, which
    // is no circle once the ends lie behind it.
    [SkippableFact]
    public void ArcsOfAnyTurnHeldAtTheirAnglesAreComputedAsInCSharp()
    {
        const long reach = 104, front = 105;
        var both = AssertSame(Prepared(Model(SyntheticArcs.HeldBulgedLeaf())), [(reach, 1.5199), (Width, 3), (Height, 2)],
            [(reach, 2), (Width, 3), (Height, 2)], [(reach, 0.5), (Width, 3), (Height, 2)]);
        var one = AssertSame(Prepared(Model(SyntheticArcs.OneHeldBulgedLeaf())), [(Width, 3), (Height, 2), (reach, 1.5712), (front, 1.4386)],
            [(Width, 3), (Height, 2), (reach, 2), (front, 1.8)], [(Width, 3), (Height, 2), (reach, 0.4), (front, 2.5)],
            [(Width, 3), (Height, 2), (reach, 0.4), (front, 0.3)]);
        // A radius an unlocked dimension holds is placed before the ends are looked at, and a chord square to the held direction has
        // no circle.
        double saved = Math.Asin((0.5 - 0.2) / 1.6);
        var unlocked = AssertSame(Prepared(Model(SyntheticArcs.OneHeldBulgedLeaf(unlockedRadius: true))),
            [(Width, 3), (Height, 2), (reach, 1.6 * Math.Cos(saved)), (front, 1.6 * Math.Cos(Math.Asin(-0.7 / 1.6)))],
            [(Width, 3), (Height, 2), (reach, 2), (front, 1.8)]);
        var square = AssertSame(Prepared(Model(SyntheticArcs.OneHeldBulgedLeaf())),
            [(Width, 3), (Height, 2), (reach, 1), (front, 1 + Math.Tan(saved))]);
        // Both ends held and one placed by nothing: no end is left free for the circle to pass through, and none is invented. Angles
        // equal up to the last bit, and an end on an axis through the centre, give the same circle.
        var placedByNothing = AssertSame(Prepared(Model(SyntheticArcs.FreeBackEndLeaf())),
            [(Width, 3), (Height, 2), (reach, Math.Sqrt(1.6 * 1.6 - 0.25))]);
        var uneven = AssertSame(Prepared(Model(SyntheticArcs.UnevenAnglesLeaf())), [(Width, 3), (Height, 2), (reach, 2)]);
        var alongAxis = AssertSame(Prepared(Model(SyntheticArcs.LeftArcLeaf())),
            [(Width, 3), (Height, 2), (front, 2 - 2 * Math.Cos(Math.PI / 6))]);

        Assert.Equal([""], placedByNothing);
        Assert.Equal([""], uneven);
        Assert.Equal([""], alongAxis);
        Assert.Equal(["", "", ""], both);
        Assert.Equal(["", "", "inconsistent", ""], one);
        Assert.Equal(["", "inconsistent"], unlocked);
        Assert.Equal(["underdetermined"], square);
    }

    // An arc of a revolution that the sketch holds at one end only moves with its ends in the page as in C#, and the type that
    // moves them apart is refused there too.
    [SkippableFact]
    public void AnArcHeldAtOneEndOfARevolutionIsComputedAsInCSharp()
    {
        const long TurnRadius = 100;
        var codes = AssertSame(Prepared(Model(FamilyRevolutionTests.HalfHeld(endOfTop: 2))),
            [(TurnRadius, 2), (Height, 2)], [(TurnRadius, 3), (Height, 4)]);
        var apart = AssertSame(Prepared(Model(FamilyRevolutionTests.HalfHeld(endOfTop: 1))),
            [(TurnRadius, 2), (Height, 2)], [(TurnRadius, 3), (Height, 2)]);

        Assert.Equal(["", ""], codes);
        Assert.Equal(["", "inconsistent"], apart);
    }

    [SkippableFact]
    public void RevolutionsAreComputedAsInCSharp()
    {
        var cylinder = AssertSame(Prepared(Model(SyntheticRevolution.Cylinder())),
            [(Width, 1), (Height, 2)], [(Width, 2.5), (Height, 0.5)], [(Width, 0), (Height, 2)]);
        var cone = AssertSame(Prepared(Model(SyntheticRevolution.Frustum())),
            [(Width, 1), (Height, 2), (Diameter, 0.5)], [(Width, 1), (Height, 2), (Diameter, 2)],
            [(Width, 1), (Height, 2), (Diameter, 1)], [(Width, 1), (Height, 2), (Diameter, -1)]);
        // A tube with a hollow in its wall: flat rings, and a loop inside a loop.
        var tube = AssertSame(Prepared(Tube()), [(Width, 2), (Height, 2)], [(Width, 3), (Height, 4)], [(Width, 0.8), (Height, 2)],
            [(Width, 2), (Height, 1)]);

        Assert.Equal(["", "", "degenerate-geometry"], cylinder);
        Assert.Equal(["", "", "", "degenerate-geometry"], cone);
        Assert.Equal(["", "", "degenerate-geometry", "degenerate-geometry"], tube);
    }

    // A swept blend between two loaded profiles in a leaning branch: the page builds the shape between the two profiles, turned back
    // by the lean, and holds a face a dimension measures to for both profiles as C# does.
    [SkippableFact]
    public void ALoadedBlendIsComputedAsInCSharp()
    {
        var records = FamilyLoadedBlendTests.Blend(referenced: true) with
        {
            Turned = new(0.3, new HashSet<int>(), new HashSet<int> { 50 }, new HashSet<int>(), new HashSet<int>(), new HashSet<int>()),
        };

        var codes = AssertSame(Prepared(Model(records)), [(Width, 2), (Height, 2), (Depth, 0.2), (Offset, 0.2)],
            [(Width, 2), (Height, 2), (Depth, 0.2), (Offset, 0.3)], [(Width, 3), (Height, 2.5), (Depth, 0.2), (Offset, 0.2)]);

        Assert.Equal(["", "inconsistent", ""], codes);
    }

    // A corner no join makes: the page holds the two ends together as C# does, and refuses a type that moves one off the other.
    [SkippableFact]
    public void ACornerNoJoinMakesIsHeldAsInCSharp()
    {
        var codes = AssertSame(Prepared(Model(FamilyRevolutionTests.Unjoined())), [(Width, 1), (Height, 2)], [(Width, 2.5), (Height, 0.5)]);

        Assert.Equal(["", ""], codes);
    }

    // A turn of less than a whole one: the page turns the profile between the same angles, either way, and closes each end with it.
    [SkippableFact]
    public void PartTurnsAreComputedAsInCSharp()
    {
        foreach (var (start, end) in new[] { (0.0, Math.PI / 2), (Math.PI / 6, -1.2 * Math.PI) })
        {
            var cylinder = SyntheticRevolution.Cylinder() with
            {
                Revolutions = [SyntheticRevolution.Turn() with { StartAngle = start, EndAngle = end }],
            };
            var turned = AssertSame(Prepared(Model(cylinder)),
                [(Width, 1), (Height, 2)], [(Width, 2.5), (Height, 0.5)], [(Width, 0), (Height, 2)]);
            Assert.Equal(["", "", "degenerate-geometry"], turned);
        }
        var tube = Tube();
        var ring = AssertSame(Prepared(tube with { Revolutions = [tube.Revolutions[0] with { StartAngle = 0.3, EndAngle = 1.6 * Math.PI }] }),
            [(Width, 2), (Height, 2)], [(Width, 3), (Height, 4)]);

        Assert.Equal(["", ""], ring);
    }

    // A parameter that gives an angle of a turn gives it in each type: the page turns the profile to it as C# does, closes a whole
    // turn without ends, and takes from C# the refusal of a type that gives no turn.
    [SkippableFact]
    public void AnglesTypesGiveAreComputedAsInCSharp()
    {
        const long Angle = 110;
        FamilyRecords Driven(double end, BuiltInParameter property) => SyntheticRevolution.Cylinder() with
        {
            Revolutions = [SyntheticRevolution.Turn() with { StartAngle = 0, EndAngle = end }],
            Associations = [new(50, (long)property, Angle)],
        };
        (long, double)[] Type(double angle) => [(Width, 1), (Height, 2), (Angle, angle)];

        var part = AssertSame(Prepared(Model(Driven(Math.PI / 2, BuiltInParameter.REVOLUTION_END_ANGLE))),
            Type(Math.PI / 2), Type(Math.PI / 3), Type(-1.2 * Math.PI), Type(2 * Math.PI), Type(0), [(Width, 1), (Height, 2)]);
        // A whole turn has no ends stored, which a part turn of another type needs.
        var whole = AssertSame(Prepared(Model(Driven(2 * Math.PI, BuiltInParameter.REVOLUTION_START_ANGLE))), Type(0), Type(Math.PI));

        Assert.Equal(["", "", "", "", "unsupported-construct", "underdetermined"], part);
        Assert.Equal(["", "degenerate-geometry"], whole);
    }

    [SkippableFact]
    public void RevolutionsOfArcsAreComputedAsInCSharp()
    {
        var rounded = AssertSame(Prepared(Model(SyntheticRevolution.Rounded())),
            [(Width, 2), (Height, 2), (Diameter, 0.5)], [(Width, 3), (Height, 4), (Diameter, 1)],
            [(Width, 2), (Height, 2), (Diameter, 2)], [(Width, 2), (Height, 2), (Diameter, 0)]);
        var kept = AssertSame(Prepared(Model(SyntheticRevolution.Rounded(heldEnds: 1))),
            [(Width, 2), (Height, 2), (Diameter, 0.5)], [(Width, 3), (Height, 2), (Diameter, 0.5)]);

        // The half of a circle closed by its diameter on the axis follows a diameter, the arc kept where it is when no end is held.
        var ball = AssertSame(Prepared(Model(SyntheticRevolution.Ball())), [(Width, 2)], [(Width, 1.5)], [(Width, 4)]);
        var loose = AssertSame(Prepared(Model(SyntheticRevolution.Ball([]))), [(Width, 2)], [(Width, 4)]);

        Assert.Equal(["", "", "degenerate-geometry", "degenerate-geometry"], rounded);
        Assert.Equal(["", "inconsistent"], kept);
        Assert.Equal(["", "", ""], ball);
        Assert.Equal(["", "inconsistent"], loose);
    }

    // A quarter of an ellipse has a semi-axis of its own along each axis of the plane: the page cuts it as C# does.
    [SkippableFact]
    public void RevolutionsOfEllipsesAreComputedAsInCSharp()
    {
        var ellipsed = AssertSame(Prepared(Model(SyntheticRevolution.Ellipsed())),
            [(Width, 2), (Height, 2), (Diameter, 0.5), (Radius, 0.3)], [(Width, 3), (Height, 4), (Diameter, 1), (Radius, 0.6)],
            [(Width, 2), (Height, 2), (Diameter, 0.5), (Radius, 0)], [(Width, 2), (Height, 2), (Diameter, 2), (Radius, 0.3)]);
        var kept = AssertSame(Prepared(Model(SyntheticRevolution.Ellipsed([2, 5]))),
            [(Width, 2), (Height, 2), (Diameter, 0.5), (Radius, 0.3)], [(Width, 2), (Height, 2), (Diameter, 0.5), (Radius, 0.4)]);

        Assert.Equal(["", "", "degenerate-geometry", "degenerate-geometry"], ellipsed);
        Assert.Equal(["", "inconsistent"], kept);
    }

    // The page gets a sweep of a profile family as any other sweep, with the relations of the drawing among its own.
    [SkippableFact]
    public void ASweepOfAProfileFamilyIsComputedAsInCSharp()
    {
        var turned = AssertSame(Prepared(SyntheticSweep.Built(
                SyntheticLoadedProfile.Swept(SyntheticLoadedProfile.RoundedRectangle(), angle: Math.PI / 2))),
            [(Width, 2), (Height, 2), (Depth, 0.2)], [(Width, 3), (Height, 4), (Depth, 0.3)], [(Width, 2), (Height, 2), (Depth, 0)]);
        var round = AssertSame(Prepared(SyntheticSweep.Built(SyntheticLoadedProfile.Swept(SyntheticLoadedProfile.Circle()))),
            [(Width, 2), (Height, 2), (Depth, 0.2)], [(Width, 3), (Height, 4), (Depth, 0.3)], [(Width, 2), (Height, 2), (Depth, 0)]);

        Assert.Equal(["", "", "degenerate-geometry"], turned);
        Assert.Equal(["", "", "degenerate-geometry"], round);
    }

    // The lengths that the formulas of the profile family give each type are parameters of the model that the page is given among the
    // values of the type, as the numbers of the host are; it computes the profile of each type from them.
    [SkippableFact]
    public void ASweepWhoseProfileLengthComesFromCalculatedFormulasIsComputedAsInCSharp()
    {
        var plain = SyntheticSweep.Built(SyntheticLoadedProfile.Swept(SyntheticLoadedProfile.Formulated()));
        RvtFamilyType Deep(double depth) => new($"depth {depth}",
        [
            new Parameter { Id = (int)Width, StorageType = StorageType.Double, Value = 2.0 },
            new Parameter { Id = (int)Height, StorageType = StorageType.Double, Value = 2.0 },
            new Parameter { Id = (int)Depth, StorageType = StorageType.Double, Value = depth },
        ]);
        var types = new RvtFamilyTypes(0, [Deep(0.2), Deep(0.4), Deep(0.8)]);
        var profile = FamilyProfileValues.Of(plain, types);
        var model = profile.Release(plain);
        long own = Assert.Single(Assert.Single(plain.ProfileFormulas).Synthetic).Value;

        var kept = AssertSame(Prepared(model),
            [(Width, 2), (Height, 2), (Depth, 0.2), (own, profile.Values[0][own])],
            [(Width, 2), (Height, 2), (Depth, 0.4), (own, profile.Values[1][own])],
            [(Width, 2), (Height, 2), (Depth, 0.8), (own, profile.Values[2][own])]);

        Assert.Empty(model.HeldPlanes);
        Assert.Equal([0.25, 0.5, 1.0], profile.Values.Select(values => values[own]));
        Assert.Equal(["", "", ""], kept);
    }

    // A sweep once round a circle is the revolution of its profile: the page takes it as that, whatever radius a type gives.
    [SkippableFact]
    public void ARingSweepIsComputedAsInCSharp()
    {
        var ring = AssertSame(Prepared(SyntheticSweep.Built(FamilyRingSweepTests.Ring())),
            [(Width, 2), (Depth, 0.2)], [(Width, 3), (Depth, 0.2)], [(Width, 3), (Depth, 0.5)]);
        Assert.Equal(["", "", ""], ring);
    }

    // A profile that stands where its leg starts, not at the corner of the path there, is drawn there in the page as in C#.
    [SkippableFact]
    public void AProfileStandingWhereItsLegStartsIsDrawnThereAsInCSharp()
    {
        var model = SyntheticSweep.Built(SyntheticSweep.Pi());
        var sweep = Assert.Single(model.Sweeps);
        int across = 3 - sweep.Normal - sweep.Steps[sweep.On].Axis;
        int At(FamilyVertex corner) => across == 0 ? corner.X : across == 1 ? corner.Y : corner.Z;
        // A corner of the path that stands elsewhere across the leg.
        int at = sweep.Path.Select(At).First(variable => model.Variables[variable].Stored != model.Variables[At(sweep.Path[sweep.On])].Stored);
        var moved = model with { Sweeps = [sweep with { ProfileAt = at }] };
        AssertSame(Prepared(moved), [(Width, 3), (Height, 4), (Depth, 0.3)], [(Width, 2), (Height, 2), (Depth, 0.2)]);
        // The profile is where the variable puts it, which is not where the corner does.
        var types = new[] { (Width, 3.0), (Height, 4.0), (Depth, 0.3) }.ToDictionary(item => item.Item1, item => item.Item2);
        Assert.NotEqual(ElementMeshes.ComputeShape(Prepared(model), null, types, MaterialOf, ElementMeshes.SmoothFacets).Elements!.Sum(e => e.Meshes.Sum(m => m.Positions.Sum())),
            ElementMeshes.ComputeShape(Prepared(moved), null, types, MaterialOf, ElementMeshes.SmoothFacets).Elements!.Sum(e => e.Meshes.Sum(m => m.Positions.Sum())));
    }

    // The forms of a leaning branch are built in its turned frame and turned back, in the page as in C#.
    [SkippableFact]
    public void TheFormsOfALeaningBranchAreTurnedBackAsInCSharp()
    {
        var model = SyntheticSweep.Built(SyntheticSweep.Pi());
        var sweep = AssertSame(Prepared(model with { Sweeps = [Assert.Single(model.Sweeps) with { Lean = 0.6 }] }),
            [(Width, 3), (Height, 4), (Depth, 0.3)], [(Width, 2), (Height, 2), (Depth, 0.2)]);
        FamilyVariable[] variables = [new(0.1, false), new(0.3, false), new(0.2, true), new(0, true), new(1, true), new(0, true), new(0.1, true)];
        FamilyEquation[] equations =
        [
            new([new(0, 1), new(1, 1), new(2, 1)], null, 1, 0.7, 10),
            new([new(1, 1)], null, 1, 0.3, 12),
        ];
        var box = new FamilyExtrusion(20, [[new(0, 3, -1), new(1, 3, -1), new(1, 4, -1), new(0, 4, -1)]], 2, 5, 6,
            new Dictionary<FamilyFaceKey, int>(), null, null) { Lean = 0.6 };
        var extrusion = AssertSame(Prepared(new FamilyModel(variables, equations, [box])), [(Width, 3)]);

        Assert.Equal(["", ""], sweep);
        Assert.Equal([""], extrusion);
    }

    [SkippableFact]
    public void SweepsAreComputedAsInCSharp()
    {
        var pi = AssertSame(Prepared(SyntheticSweep.Built(SyntheticSweep.Pi())),
            [(Width, 3), (Height, 4), (Depth, 0.3)], [(Width, 2), (Height, 2), (Depth, 0.2)],
            [(Width, 3), (Height, 4), (Depth, 1.6)], [(Width, 3), (Height, 0.2), (Depth, 0.3)], [(Width, 3), (Height, 4)]);
        var frame = AssertSame(Prepared(SyntheticSweep.Built(SyntheticSweep.Frame())),
            [(Width, 3), (Height, 4), (Depth, 0.3)], [(Width, 0.5), (Height, 4), (Depth, 0.3)]);
        var rounded = AssertSame(Prepared(SyntheticSweep.Built(SyntheticSweep.Rounded())),
            [(Width, 2), (Height, 2), (Depth, 0.2)], [(Width, 3), (Height, 4), (Depth, 0.2)], [(Width, 2), (Height, 2), (Depth, 0.3)]);
        var split = AssertSame(Prepared(SyntheticSweep.Built(SyntheticSweep.Split(0))),
            [(Width, 2), (Height, 2), (Depth, 0.2), (Offset, 0)], [(Width, 2), (Height, 2), (Depth, 0.2), (Offset, 0.1)]);

        var outside = AssertSame(Prepared(SyntheticSweep.Built(SyntheticSweep.Outside())),
            [(Width, 2), (Height, 2), (Depth, 0.1), (Offset, 0.5)], [(Width, 2), (Height, 2), (Depth, 0.1), (Offset, 2.05)]);
        // A circle of two half arcs of four facets each, and a path that starts where a plane puts the face at its start.
        var round = AssertSame(Prepared(SyntheticSweep.Built(SyntheticSweep.Round(4))),
            [(Width, 2), (Height, 2), (Depth, 0.2)], [(Width, 3), (Height, 4), (Depth, 0.3)], [(Width, 2), (Height, 2), (Depth, 0)]);
        var capped = AssertSame(Prepared(SyntheticSweep.Built(SyntheticSweep.Capped())),
            [(Width, 3), (Height, 4), (Depth, 0.3), (Offset, 0.5)], [(Width, 3), (Height, 4), (Depth, 0.3), (Offset, 0.25)],
            [(Width, 3), (Height, 4), (Depth, 0.3), (Offset, 4)]);
        // A quarter arc between two legs, which the radius shortens, and one that is the whole path.
        var bent = AssertSame(Prepared(SyntheticSweep.Built(SyntheticSweep.Bent())),
            [(Width, 2), (Height, 2), (Depth, 0.2), (SyntheticSweep.Bend, 0.5)], [(Width, 3), (Height, 4), (Depth, 0.2), (SyntheticSweep.Bend, 0.8)],
            [(Width, 2), (Height, 2), (Depth, 0.2), (SyntheticSweep.Bend, 2)], [(Width, 2), (Height, 2), (Depth, 0.2), (SyntheticSweep.Bend, 0.05)]);
        // Lines of a profile carried round the arc: rings in planes and cylinders.
        var lined = AssertSame(Prepared(SyntheticSweep.Built(SyntheticSweep.PiOnABend())),
            [(Width, 2), (Height, 2), (Depth, 0.2), (SyntheticSweep.Bend, 0.5)], [(Width, 3), (Height, 4), (Depth, 0.2), (SyntheticSweep.Bend, 0.8)]);
        Assert.Equal(["", ""], lined);
        var framed = AssertSame(Prepared(SyntheticSweep.Built(SyntheticSweep.RoundedFrame())),
            [(Width, 2), (Height, 2), (Depth, 0.2), (SyntheticSweep.Bend, 0.5)], [(Width, 3), (Height, 2.5), (Depth, 0.2), (SyntheticSweep.Bend, 0.4)]);
        Assert.Equal(["", ""], framed);
        var elbow = AssertSame(Prepared(SyntheticSweep.Built(SyntheticSweep.Elbow())),
            [(Width, 2), (Height, 2), (Depth, 0.2), (SyntheticSweep.Bend, 0.5)], [(Width, 2), (Height, 2), (Depth, 0.2), (SyntheticSweep.Bend, 0.8)],
            [(Width, 2), (Height, 2), (Depth, 0.2), (SyntheticSweep.Bend, 0.05)]);
        // An arc of any angle that is the whole path: the angle is a parameter, and a type may turn the arc as far as a half turn.
        var turned = AssertSame(Prepared(SyntheticSweep.Built(SyntheticSweep.Turned())),
            Angled(Math.PI / 2), Angled(Math.PI / 4), Angled(Math.PI / 3), Angled(Math.PI), Angled(3.5), Angled(0),
            [(Width, 2), (Height, 2), (Depth, 0.2), (SyntheticSweep.Bend, 0.05), (SyntheticSweep.SweepAngle, Math.PI / 4)]);
        var turnedBack = AssertSame(Prepared(SyntheticSweep.Built(SyntheticSweep.Turned(Math.PI / 4, backwards: true))),
            Angled(Math.PI / 4), Angled(Math.PI / 2));
        Assert.Equal(["", "", "", "", "degenerate-geometry", "degenerate-geometry", "degenerate-geometry"], turned);
        Assert.Equal(["", ""], turnedBack);
        // An arc drawn either side of a plane, swept from its middle: the page turns the profile to the ends as the model does.
        var middle = AssertSame(Prepared(SyntheticSweep.Built(SyntheticSweep.Middle())),
            Angled(Math.PI / 2), Angled(Math.PI / 4), Angled(Math.PI / 3), Angled(2.5));
        Assert.Equal(["", "", "", ""], middle);
        // A type that turns it through none, half a turn or more, or a negative angle is not one the side of the circle is known for.
        Assert.Equal(["inconsistent", "inconsistent", "inconsistent", "inconsistent", ""],
            AssertSame(Prepared(SyntheticSweep.Built(SyntheticSweep.Middle())),
                Angled(0), Angled(Math.PI), Angled(3.5), Angled(-0.5), Angled(Math.PI - 1e-6)));
        // A rectangle carried round it, cut as the file cuts it.
        var middleRectangle = AssertSame(Prepared(SyntheticSweep.Built(SyntheticSweep.MiddleRectangle())),
            Angled(Math.PI / 2), Angled(Math.PI / 3));
        Assert.Equal(["", ""], middleRectangle);
        // A radius that an arc of another sketch holds, given to the path by an alignment of the two arcs.
        var aligned = AssertSame(Prepared(SyntheticSweep.Built(SyntheticSweep.Aligned())),
            [(Width, 2), (Height, 2), (Depth, 0.2), (SyntheticSweep.Bend, 0.5), (SyntheticSweep.SweepAngle, Math.PI / 2)],
            [(Width, 2), (Height, 2), (Depth, 0.2), (SyntheticSweep.Bend, 0.7), (SyntheticSweep.SweepAngle, Math.PI / 2)]);
        Assert.Equal(["", ""], aligned);
        // A followed arc of which a type turns the radius inside out.
        (long, double)[] Followed(double radius) =>
        [
            (Width, 2), (Height, 2), (Depth, 0.2), (SyntheticSweep.Bend, 0.5), (SyntheticSweep.SweepAngle, Math.PI / 2),
            (SyntheticSweep.ArcRadius, radius),
        ];
        var followed = AssertSame(Prepared(SyntheticSweep.Built(SyntheticSweep.Followed())), Followed(0.5), Followed(-0.5), Followed(0));
        Assert.Equal(["", "inconsistent", "inconsistent"], followed);
        // The end faces of a circle the file stores looking into the solid, on a straight path and on an arc.
        var roundModel = SyntheticSweep.Built(SyntheticSweep.Round(4));
        var roundTurned = AssertSame(Prepared(roundModel with { Sweeps = [Assert.Single(roundModel.Sweeps) with { CapsTurned = FamilyEnds.Both }] }),
            [(Width, 2), (Height, 2), (Depth, 0.2)], [(Width, 3), (Height, 4), (Depth, 0.3)], [(Width, 2), (Height, 2), (Depth, 0)]);
        var arcModel = SyntheticSweep.Built(SyntheticSweep.Turned());
        var arcTurned = AssertSame(Prepared(arcModel with
            {
                Sweeps = [SyntheticSweep.CutAs(Assert.Single(arcModel.Sweeps), 9) with { CapsTurned = FamilyEnds.Both }],
            }), Angled(Math.PI / 2), Angled(Math.PI / 3), Angled(0.2));
        Assert.Equal(["", "", "degenerate-geometry"], roundTurned);
        // Data written before the ends were told apart says true where both are turned: the script reads it so.
        var both = Prepared(roundModel with { Sweeps = [Assert.Single(roundModel.Sweeps) with { CapsTurned = FamilyEnds.Both }] });
        var saved = new Dictionary<long, double> { [Width] = 2, [Height] = 2, [Depth] = 0.2 };
        var (data, _) = FamilyTypeProgram.Describe(both, null, [saved], MaterialOf, IsMaterial, Scale, ElementMeshes.SmoothFacets);
        Assert.Contains("\"capsTurned\":3", data);
        Compare([ElementMeshes.ComputeShape(both, null, saved, MaterialOf, ElementMeshes.SmoothFacets)],
            Run(data.Replace("\"capsTurned\":3", "\"capsTurned\":true")), "data of before", both);
        Assert.Equal(["", "", ""], arcTurned);
        Assert.Equal(["", "", "degenerate-geometry"], round);
        Assert.Equal(["", "", "degenerate-geometry"], capped);
        // Three arcs in a row leave two legs of no length: the leg that ends the path folds back across the one that starts it.
        var folded = AssertSame(Prepared(SyntheticSweep.Folded()),
            [(Width, 2), (Height, 2), (Depth, 0.2), (SyntheticSweep.Bend, 0.5), (SyntheticSweep.Reach, 0.7)],
            [(Width, 2), (Height, 2), (Depth, 0.2), (SyntheticSweep.Bend, 0.5), (SyntheticSweep.Reach, 1.5)]);
        Assert.Equal(["", "degenerate-geometry"], folded);
        // Arcs cut as their faces in the file say, by the chords of the edges of the profile, the circle in nine facets to a half. A type
        // that turns the arc through another angle, or gives it another radius, cuts it anew.
        var turnModel = SyntheticSweep.Built(SyntheticSweep.Turned());
        var cutTurn = AssertSame(Prepared(turnModel with { Sweeps = [SyntheticSweep.CutAs(Assert.Single(turnModel.Sweeps), 9)] }),
            Angled(Math.PI / 2), Angled(Math.PI / 3), Angled(1), Angled(Math.PI), Angled(0.2));
        Assert.Equal(["", "", "", "", ""], cutTurn);
        var foldModel = SyntheticSweep.Folded();
        var cutFold = AssertSame(Prepared(foldModel with { Sweeps = [SyntheticSweep.CutAs(Assert.Single(foldModel.Sweeps), 9)] }),
            [(Width, 2), (Height, 2), (Depth, 0.2), (SyntheticSweep.Bend, 0.5), (SyntheticSweep.Reach, 0.7)]);
        Assert.Equal([""], cutFold);
        // A profile whose halves meet nearest to and furthest from the centre: each edge is cut in divisions of its own, and the
        // corners of one on a line of the other are on its chords.
        var poleModel = SyntheticSweep.Oriented(2, new FamilyStep(0, 1), 1);
        var cutPoles = AssertSame(Prepared(poleModel with { Sweeps = [SyntheticSweep.CutAs(Assert.Single(poleModel.Sweeps), 9)] }),
            [(SyntheticSweep.Bend, 0.6), (SyntheticSweep.SweepAngle, 1)], [(SyntheticSweep.Bend, 0.6), (SyntheticSweep.SweepAngle, 2)],
            [(SyntheticSweep.Bend, 1.3), (SyntheticSweep.SweepAngle, 3)], [(SyntheticSweep.Bend, 0.15), (SyntheticSweep.SweepAngle, 0.2)]);
        Assert.Equal(["", "", "", ""], cutPoles);
        var excessive = AssertSame(Prepared(poleModel with { Sweeps = [SyntheticSweep.CutAs(Assert.Single(poleModel.Sweeps), 9)] }),
            [(SyntheticSweep.Bend, 18211807.29117827), (SyntheticSweep.SweepAngle, Math.PI)]);
        Assert.Equal(["degenerate-geometry"], excessive);
        // Asked for no facets of its own, the script cuts the arc by the chords too.
        var flat = Prepared(poleModel with { Sweeps = [SyntheticSweep.CutAs(Assert.Single(poleModel.Sweeps), 9)] });
        var asSaved = new Dictionary<long, double> { [SyntheticSweep.Bend] = 0.6, [SyntheticSweep.SweepAngle] = 1 };
        var (flatData, _) = FamilyTypeProgram.Describe(flat, null, [asSaved], MaterialOf, IsMaterial, Scale, 0);
        Assert.Equal(1, Compare([ElementMeshes.ComputeShape(flat, null, asSaved, MaterialOf, 0)], Run(flatData), "synthetic", flat));
        // Data written before the arcs were cut by the chords names a step for each arc: the script cuts it so.
        var (uncut, _) = FamilyTypeProgram.Describe(Prepared(turnModel), null,
            [Angled(Math.PI / 2).ToDictionary(value => value.Item1, value => value.Item2)], MaterialOf, IsMaterial, Scale, ElementMeshes.SmoothFacets);
        Assert.Contains("\"ringsByRule\":false", uncut);
        int Triangles(string data) => Run(data)[0].Elements!.Sum(element => element.Meshes.Sum(mesh => mesh.Indices.Length / 3));
        Assert.True(Triangles(uncut.Replace("\"ringsByRule\":false", "\"ringSteps\":[0.5235987755982988]")) < Triangles(uncut));
        Assert.Equal(["", "", "degenerate-geometry", "degenerate-geometry"], bent);
        Assert.Equal(["", "", "degenerate-geometry"], elbow);

        Assert.Equal(["", "degenerate-geometry"], outside);
        Assert.Equal(["", "", "degenerate-geometry", "degenerate-geometry", "underdetermined"], pi);
        Assert.Equal(["", "degenerate-geometry"], frame);
        Assert.Equal(["", "", "inconsistent"], rounded);
        Assert.Equal(["", "degenerate-geometry"], split);
    }

    // An arc that is the whole path, whichever way it lies, with a profile moved off the path and with a hole: the types are a radius
    // and an angle, and the angle of none or of more than a half turn is no sweep.
    [SkippableTheory]
    [MemberData(nameof(FamilySweepTests.Orientations), MemberType = typeof(FamilySweepTests))]
    public void ArcsOfEveryOrientationAreComputedAsInCSharp(int normal, int along, int way, int centre)
    {
        var model = SyntheticSweep.Oriented(normal, new FamilyStep(along, way), centre, offset: 0.15, hollow: true);

        var codes = AssertSame(Prepared(model),
            [(SyntheticSweep.Bend, 0.6), (SyntheticSweep.SweepAngle, 1)], [(SyntheticSweep.Bend, 0.35), (SyntheticSweep.SweepAngle, 2.5)],
            [(SyntheticSweep.Bend, 0.6), (SyntheticSweep.SweepAngle, 0)], [(SyntheticSweep.Bend, 0.6), (SyntheticSweep.SweepAngle, 3.5)]);

        Assert.Equal(["", "", "degenerate-geometry", "degenerate-geometry"], codes);
        // The same with the end faces, the ring of this profile with its hole, as the file stores them looking into the solid.
        var turned = AssertSame(Prepared(model with { Sweeps = [Assert.Single(model.Sweeps) with { CapsTurned = FamilyEnds.Both }] }),
            [(SyntheticSweep.Bend, 0.6), (SyntheticSweep.SweepAngle, 1)], [(SyntheticSweep.Bend, 0.35), (SyntheticSweep.SweepAngle, 2.5)]);
        Assert.Equal(["", ""], turned);
        // And with those of one end only, which the file stores so for some sweeps.
        foreach (var end in new[] { FamilyEnds.Start, FamilyEnds.End })
            Assert.Equal([""], AssertSame(Prepared(model with { Sweeps = [Assert.Single(model.Sweeps) with { CapsTurned = end }] }),
                [(SyntheticSweep.Bend, 0.6), (SyntheticSweep.SweepAngle, 1)]));
    }

    // A profile moved to one side of the path reaches the centre of the arc when the centre is on that side, and is clear of it when
    // the centre is on the other: a radius of 0.35 shows which.
    [SkippableTheory]
    [MemberData(nameof(FamilySweepTests.Orientations), MemberType = typeof(FamilySweepTests))]
    public void ArcsWhoseProfileReachesTheirCentreFromOneSideAreComputedAsInCSharp(int normal, int along, int way, int centre)
    {
        double q = FamilySweepTests.CentreSide(normal, along, way, centre);
        foreach (double offset in new[] { 0.3, -0.3 })
        {
            var model = SyntheticSweep.Oriented(normal, new FamilyStep(along, way), centre, offset);

            var codes = AssertSame(Prepared(model),
                [(SyntheticSweep.Bend, 0.35), (SyntheticSweep.SweepAngle, 1)], [(SyntheticSweep.Bend, 0.7), (SyntheticSweep.SweepAngle, 1)]);

            Assert.Equal([q * offset > 0 ? "degenerate-geometry" : "", ""], codes);
        }
    }

    // The radius and the angle of an arc that is the whole path are what places the sweep: with nothing that gives either, the type
    // says nothing of where the sweep is.
    [SkippableFact]
    public void AnArcWhoseRadiusOrAngleNothingGivesIsRefusedAsInCSharp()
    {
        var model = SyntheticSweep.Built(SyntheticSweep.Turned());
        var turn = Assert.Single(model.Sweeps).Turn!.Value;
        FamilyModel Without(int variable) => model with
        {
            Equations = [.. model.Equations.Where(equation => equation.Terms.All(term => term.Variable != variable))],
        };

        var radius = AssertSame(Prepared(Without(turn.Radius)), Angled(Math.PI / 4));
        var angle = AssertSame(Prepared(Without(turn.Angle)), Angled(Math.PI / 4));
        var both = AssertSame(Prepared(model), Angled(Math.PI / 4));

        // A type that gives the angle another number moves the far end of an arc whose radius nothing gives: refused. An angle
        // that nothing gives breaks no relation by the number a type has for it, and the arc stays as drawn.
        Assert.Equal(["underdetermined"], radius);
        Assert.Equal([""], angle);
        Assert.Equal([""], both);
    }

    // A group that nothing of a checked kind holds stays where it is stored: a type that moves it, here the far end of the arc by
    // another angle, is refused.
    [SkippableFact]
    public void AGroupWithoutAVerifiedAnchorStaysAsInCSharp()
    {
        var turned = SyntheticSweep.Turned(Math.PI / 4);
        var loose = turned with { Dimensions = [.. turned.Dimensions.Where(dimension => dimension.Id is not (30 or 33))] };

        var codes = AssertSame(Prepared(SyntheticSweep.Built(loose)), Angled(Math.PI / 4), Angled(Math.PI / 3));

        Assert.Equal(["", "unverified-anchor"], codes);
    }

    // A group held by its oldest element of a verified kind is moved by a type that changes its width, here with a model line
    // holding the right side: the page is told no stay for it, as C# refuses none.
    [SkippableFact]
    public void AGroupHeldByAModelLineMovesAsInCSharp()
    {
        var codes = AssertSame(Prepared(Model(SyntheticFamily.HeldByModelLine())), [(Width, 3), (Height, 2)], [(Width, 4), (Height, 2)]);

        Assert.Equal(["", ""], codes);
    }

    // The same line in the sketch of a form no type draws holds nothing established: the page is told the stay, and refuses the
    // wider type as C# does.
    [SkippableFact]
    public void AGroupHeldByALineOfAnUndrawnFormIsRefusedAsInCSharp()
    {
        var held = SyntheticFamily.HeldByModelLine();
        held = held with
        {
            UndrawnForms = new HashSet<int> { 80 },
            Referrers = [.. held.Referrers, new(60, "VarSketch", "SketchBase.m_userId", 80)],
        };

        var codes = AssertSame(Prepared(Model(held)), [(Width, 3), (Height, 2)], [(Width, 4), (Height, 2)]);

        Assert.Equal(["", "unverified-anchor"], codes);
    }

    [SkippableFact]
    public void ALabelledDimensionOfNoLengthIsComputedAsInCSharp()
    {
        const long Apron = 102;
        var codes = AssertSame(Prepared(Model(SyntheticFamily.RaisedApron(Apron))), [(Width, 3), (Height, 2), (Apron, 0.5)],
            [(Width, 3), (Height, 2), (Apron, 0)], [(Width, 3), (Height, 2), (Apron, -0.5)]);

        Assert.Equal(["", "", "degenerate-geometry"], codes);
    }

    // A plane of an instance that misses the point the instance stands at stays as far from it as in the saved type, which holds
    // while a type gives the instance what the saved type does. One that gives it another number, or none, is refused, here
    // although no type shows the instance: what is aligned to its plane goes where the plane goes.
    [SkippableFact]
    public void APlaneOfAnInstanceHeldAsSavedRefusesATypeThatChangesTheInstanceAsInCSharp()
    {
        const long Given = 103;
        var leaf = SyntheticFamily.Leaf();
        var records = leaf with
        {
            Dimensions = [.. leaf.Dimensions, SyntheticFamily.Alignment(62, 0, (3, 0, -1), (60, 2, -1))],
            Instances = [new FamilyInstanceRecord(60, 61, 61, [1, 0.25, 2], [[1, 0, 0], [0, 1, 0], [0, 0, 1]], -1)],
            Symbols = [new FamilySymbolRecord(61, 999, [], new Dictionary<int, FamilyLocalPlane> { [2] = new([0.5, 0, 0], [1, 0, 0]) })],
            Associations = [.. leaf.Associations, new(60, 555, Given)],
        };
        var prepared = Prepared(Model(records)) with
        {
            SavedValues = new Dictionary<long, double> { [Width] = 3, [Height] = 2, [Given] = 1 },
        };

        var codes = AssertSame(prepared, [(Width, 3), (Height, 2), (Given, 1)], [(Width, 5), (Height, 4), (Given, 1)],
            [(Width, 3), (Height, 2), (Given, 2)], [(Width, 3), (Height, 2)]);

        Assert.Equal(["", "", "unsupported-construct", "unsupported-construct"], codes);
    }

    // The width of a box whose X group nothing of a checked kind holds is also locked at the saved one: another width contradicts
    // the lock, which is said before that it moves the group.
    [SkippableFact]
    public void AnInconsistentTypeThatMovesAGroupThatStaysIsInconsistentAsInCSharp()
    {
        var leaf = SyntheticFamily.Leaf();
        var locked = leaf with
        {
            Planes = [.. leaf.Planes.Select(plane => plane.ElementId == 1 ? plane with { ReferenceName = 12 } : plane)],
            Dimensions = [.. leaf.Dimensions, SyntheticFamily.Linear(25, 0, 12, [(2, 0, -1), (3, 0, -1)], [1], [-1], [3])],
        };

        var codes = AssertSame(Prepared(Model(locked)), [(Width, 3), (Height, 2)], [(Width, 4), (Height, 2)]);

        Assert.Equal(["", "inconsistent"], codes);
    }

    [SkippableFact]
    public void AMaterialAndAVisibilityParameterOfASweepActAsInCSharp()
    {
        var model = SyntheticSweep.Built(SyntheticSweep.Rounded());
        model = model with { Sweeps = [model.Sweeps[0] with { MaterialParameterId = Finish, VisibilityParameterId = Visible }] };

        var codes = AssertSame(Prepared(model),
            [(Width, 2), (Height, 2), (Depth, 0.2), (Finish, 7), (Visible, 1)],
            [(Width, 2), (Height, 2), (Depth, 0.2), (Finish, 1234), (Visible, 1)],
            [(Width, 2), (Height, 2), (Depth, 0.2), (Visible, 0)], [(Width, 2), (Height, 2), (Depth, 0.2), (Finish, 7)],
            [(Width, 2), (Height, 2), (Depth, 0.2), (Visible, 1)]);

        Assert.Equal(["", "", "", "underdetermined", "underdetermined"], codes);
    }

    [SkippableFact]
    public void HolesAndCombinationsAreComputedAsInCSharp()
    {
        // A plate with a round hole and a ring, joined; and an element of the shape that the model holds nothing of.
        var model = new FamilyModel(
            [
                new(-2, true), new(2, true), new(-2, true), new(2, true), new(0, true), new(0.5, false), new(-0.5, false),
                new(0.5, false), new(0, true), new(1, false), new(1, false), new(-1, false), new(0.5, false), new(-0.5, false),
                new(0.5, false),
            ],
            [
                Labelled(5, 1), Labelled(6, -1), Labelled(7, 1), Labelled(9, 1, Height),
                Labelled(10, 2), Labelled(11, -2), Labelled(12, 1), Labelled(13, -1), Labelled(14, 1),
            ],
            [
                new(50, [[new(0, 2, 0), new(1, 2, 0), new(1, 3, 0), new(0, 3, 0)], [new(5, 4, 0), new(6, 4, 0)]], 2, 8, 9,
                    new Dictionary<FamilyFaceKey, int> { [new(FamilyFaceKind.EndCap, 0)] = 7 }, null, null,
                    [[null, null, null, null], Circle(4, 4, 7)]),
                new(51, [[new(10, 4, 0), new(11, 4, 0)], [new(12, 4, 0), new(13, 4, 0)]], 2, 9, 3,
                    new Dictionary<FamilyFaceKey, int>(), null, null, [Circle(4, 4, 10), Circle(4, 4, 14)]),
            ])
        {
            Combinations = [new(60, [50, 51])],
        };
        var prepared = Prepared(model) with { Elements = [60, 999] };

        var codes = AssertSame(prepared, [(Radius, 0.5), (Height, 1)], [(Radius, 0.75), (Height, 1.5)], [(Radius, 1.5), (Height, 1)],
            [(Radius, 2.5), (Height, 1)]);

        Assert.Equal(["", "", "", "degenerate-geometry"], codes);

        static FamilyEquation Labelled(int variable, int sign, long parameter = Radius) =>
            new([new(variable, 1)], parameter, sign, 0, 70 + variable);
        static IReadOnlyList<FamilyArcSegment?> Circle(int centreU, int centreV, int radius) =>
            [new FamilyArcSegment(centreU, centreV, radius, 1, 0, 2, 12), new FamilyArcSegment(centreU, centreV, radius, 1, 2, 2, 12)];
    }

    // Two boxes 3 by 1 by 2 side by side along their length, the second moved and risen by what is given: where they share a part or
    // touch, the combination is without the faces that lie inside it, and where they stand apart it has all of both. A small step is
    // still a step; one too small for the join to tell its sides apart gives no closed shape, and both boxes are drawn whole.
    [SkippableTheory]
    [InlineData(2, 0, 2 * (5 * 1 + 5 * 2 + 1 * 2))]
    [InlineData(3, 0, 2 * (6 * 1 + 6 * 2 + 1 * 2))]
    [InlineData(4, 0, 2 * 2 * (3 * 1 + 3 * 2 + 1 * 2))]
    [InlineData(2, 5e-7, 2 * (5 * 1 + 5 * 2 + 1 * 2))]
    [InlineData(2, 1.5e-7, 2 * 2 * (3 * 1 + 3 * 2 + 1 * 2))]
    public void TheFormsOfACombinationWithoutVoidsAreJoinedAsInCSharp(double shift, double rise, double area)
    {
        FamilyVariable[] variables = [new(0, true), new(3, true), new(shift, true), new(shift + 3, true), new(0, true), new(1, true),
            new(0, true), new(2, true), new(2 + rise, true)];
        FamilyExtrusion Box(int id, int left, int right, int top) => new(id,
            [[new(left, 4, -1), new(right, 4, -1), new(right, 5, -1), new(left, 5, -1)]], 2, 6, top, new Dictionary<FamilyFaceKey, int>(), null, null);
        var prepared = Cut(new FamilyModel(variables, [], [Box(50, 0, 1, 7), Box(51, 2, 3, 8)]) { Combinations = [new(60, [50, 51])] }, _ => 7);

        Assert.Equal([""], AssertSame(prepared, [(Width, 3)]));
        var mesh = Assert.Single(Assert.Single(ElementMeshes.ComputeShape(prepared, null, new Dictionary<long, double>(), MaterialOf, 0).Elements!).Meshes);
        Assert.Equal(area, Area(mesh), 1e-4);
    }

    // A corner of one form stands out of a sloped side of another by less than the distance the sides of a face are asked at: the
    // pieces there are lost and their neighbours run to corners that differ by less than a wall can be thick, which are one.
    [SkippableTheory]
    [InlineData(3e-7)]
    [InlineData(-3e-7)]
    public void ACornerThatStandsOutOfASlopedSideByAHairIsOneWithItAsInCSharp(double standing)
    {
        var variables = new List<FamilyVariable>();
        int At(double value)
        {
            var found = variables.FindIndex(variable => variable.Stored == value);
            if (found >= 0) return found;
            variables.Add(new(value, true));
            return variables.Count - 1;
        }
        // Prisms along the first axis over polygons of the other two, from one position to another.
        FamilyExtrusion Prism(int id, double from, double to, params (double Y, double Z)[] polygon) => new(id,
            [[.. polygon.Select(corner => new FamilyVertex(-1, At(corner.Y), At(corner.Z)))]], 0, At(from), At(to),
            new Dictionary<FamilyFaceKey, int>(), null, null);
        var wedge = Prism(50, 0, 12, (0, 0), (10, 0), (10, 5), (0, 10));
        var block = Prism(51, 6, 12, (2, 1), (8, 1), (8, 6 + standing), (2, 8));
        var prepared = Cut(new FamilyModel([.. variables], [], [wedge, block]) { Combinations = [new(60, [50, 51])] }, _ => 7);

        Assert.Equal([""], AssertSame(prepared, [(Width, 3)]));
        var shape = ElementMeshes.ComputeShape(prepared, null, new Dictionary<long, double>(), MaterialOf, 0);
        Assert.NotNull(shape.Elements);
    }

    // A blend whose sides lie in no plane stands on a prism that holds its start: the page joins them as C# does, each side in two
    // triangles.
    [SkippableFact]
    public void ABlendWithSidesThatAreNotFlatIsJoinedToAPrismAsInCSharp()
    {
        var variables = new List<FamilyVariable>();
        int At(double value)
        {
            value = Math.Round(value, 12);
            var found = variables.FindIndex(variable => variable.Stored == value);
            if (found >= 0) return found;
            variables.Add(new(value, true));
            return variables.Count - 1;
        }
        FamilyVertex Corner(double degrees, double radius) =>
            new(-1, At(radius * Math.Cos(degrees * Math.PI / 180)), At(radius * Math.Sin(degrees * Math.PI / 180)));
        // A round prism of twelve sides along the first axis, and over its end a blend from the hexagon on its corners to a
        // larger one turned a fifth of a side: the edges of a side are not parallel.
        var prism = new FamilyExtrusion(50, [[.. Enumerable.Range(0, 12).Select(i => Corner(30 * i, 1))]], 0, At(0), At(1),
            new Dictionary<FamilyFaceKey, int>(), null, null);
        var blend = new FamilyExtrusion(51, [[.. Enumerable.Range(0, 6).Select(i => Corner(60 * i, 1))]], 0, At(1), At(2),
            new Dictionary<FamilyFaceKey, int>(), null, null)
        {
            Blend = new([.. Enumerable.Range(0, 6).Select(i => Corner(60 * i + 20, 1.6))], null, false, false),
        };
        var prepared = Cut(new FamilyModel([.. variables], [], [prism, blend]) { Combinations = [new(60, [50, 51])] }, _ => 7);

        Assert.Equal([""], AssertSame(prepared, [(Width, 3)]));
        var shape = ElementMeshes.ComputeShape(prepared, null, new Dictionary<long, double>(), MaterialOf, 0);
        Assert.NotNull(shape.Elements);
    }

    // The branch of a tee has the radius of its run: finely cut, their facets all but touch where the two are widest.
    [SkippableTheory]
    [InlineData(0.026)]
    [InlineData(0.05)]
    public void RoundFormsOfOneRadiusThatMeetAreJoinedAsInCSharp(double radius)
    {
        // Variables: 0 the axes, 1 and 2 the ends of the radius, 3 and 4 the ends of the run and of the branch.
        FamilyVariable[] variables = [new(0, true), new(radius, true), new(-radius, true), new(-1, true), new(1, true)];
        FamilyArcSegment?[] halves = [new(0, 0, 1, 1, 0, 2, 12), new(0, 0, 1, 1, 2, 2, 12)];
        FamilyExtrusion Round(int id, int axis, int from) => new(id, [[Corner(axis, 1), Corner(axis, 2)]], axis, from, 4,
            new Dictionary<FamilyFaceKey, int>(), null, null, [halves]);
        static FamilyVertex Corner(int axis, int u) => axis switch { 0 => new(-1, u, 0), 1 => new(0, -1, u), _ => new(u, 0, -1) };
        var prepared = Cut(new FamilyModel(variables, [], [Round(50, 2, 3), Round(51, 0, 0)]) { Combinations = [new(60, [50, 51])] }, _ => 7);

        Assert.Equal([""], AssertSame(prepared, [(Width, 3)]));
        var mesh = Assert.Single(Assert.Single(ElementMeshes.ComputeShape(prepared, null, new Dictionary<long, double>(), MaterialOf, 720).Elements!).Meshes);
        // Both rods whole, less the round end of the branch, the lens it leaves in the run and what of its side is inside the run.
        double whole = 2 * Math.PI * radius * 3 + 3 * Math.PI * radius * radius;
        Assert.Equal(whole - 8 * radius * radius, Area(mesh), 0.002 * whole);
    }

    // Which form gives a face that two of them share its material is not known, so forms of more than one material are not joined: each
    // is drawn whole, in the materials it has.
    [SkippableFact]
    public void TheFormsOfACombinationThatDifferInMaterialAreDrawnWholeAsInCSharp()
    {
        FamilyVariable[] variables = [new(0, true), new(3, true), new(2, true), new(5, true), new(0, true), new(1, true), new(0, true), new(2, true)];
        FamilyExtrusion Box(int id, int left, int right) => new(id,
            [[new(left, 4, -1), new(right, 4, -1), new(right, 5, -1), new(left, 5, -1)]], 2, 6, 7, new Dictionary<FamilyFaceKey, int>(), null, null);
        var prepared = Cut(new FamilyModel(variables, [], [Box(50, 0, 1), Box(51, 2, 3)]) { Combinations = [new(60, [50, 51])] },
            part => part == 50 ? 7 : 8);

        Assert.Equal([""], AssertSame(prepared, [(Width, 3)]));
        var meshes = Assert.Single(ElementMeshes.ComputeShape(prepared, null, new Dictionary<long, double>(), MaterialOf, 0).Elements!).Meshes;
        Assert.Equal([22, 22], meshes.Select(mesh => Math.Round(Area(mesh), 9)));
    }

    // A member the file stores whole joins as its faces say, for every type, with the member the type moves.
    [SkippableFact]
    public void AMemberTheFileStoresWholeIsJoinedAsInCSharp()
    {
        FamilyVariable[] variables = [new(0, true), new(3, false), new(0, true), new(1, true), new(0, true), new(2, true)];
        var box = new FamilyExtrusion(50, [[new(0, 2, -1), new(1, 2, -1), new(1, 3, -1), new(0, 3, -1)]], 2, 4, 5,
            new Dictionary<FamilyFaceKey, int>(), null, null);
        // A unit cube two feet high, apart from the box, looking out.
        GeoFace Face(double[] normal, params double[][] corners) =>
            new(corners[0], normal) { OuterVertices = [.. corners], NestedRenderStyleId = 7 };
        var held = new GeoFace[]
        {
            Face([0, 0, -1], [8, 0, 0], [8, 1, 0], [9, 1, 0], [9, 0, 0]), Face([0, 0, 1], [8, 0, 2], [9, 0, 2], [9, 1, 2], [8, 1, 2]),
            Face([0, -1, 0], [8, 0, 0], [9, 0, 0], [9, 0, 2], [8, 0, 2]), Face([0, 1, 0], [8, 1, 0], [8, 1, 2], [9, 1, 2], [9, 1, 0]),
            Face([-1, 0, 0], [8, 0, 0], [8, 0, 2], [8, 1, 2], [8, 1, 0]), Face([1, 0, 0], [9, 0, 0], [9, 1, 0], [9, 1, 2], [9, 0, 2]),
        };
        var model = new FamilyModel(variables, [new([new(1, 1)], Width, 1, 0, 70)], [box])
        {
            Combinations = [new(60, [50, 51])],
            Frozen = new Dictionary<int, IReadOnlyList<GeoFace>> { [51] = held },
        };
        var prepared = Cut(model, _ => 7);

        Assert.Equal(["", ""], AssertSame(prepared, [(Width, 3)], [(Width, 4)]));
        var mesh = Assert.Single(Assert.Single(ElementMeshes.ComputeShape(prepared, null, new Dictionary<long, double> { [Width] = 4 }, MaterialOf, 0).Elements!).Meshes);
        Assert.Equal(2 * (4 * 1 + 4 * 2 + 1 * 2) + 2 * (1 + 2 + 2), Area(mesh), 1e-9);
    }

    // A form that lies wholly inside another adds nothing to the shape: no face of it, and no cavity.
    [SkippableFact]
    public void AFormInsideAnotherOfItsCombinationIsNotDrawnAsInCSharp()
    {
        FamilyVariable[] variables = [new(0, true), new(3, true), new(1, true), new(2, true)];
        FamilyExtrusion Box(int id, int low, int high) => new(id,
            [[new(low, low, -1), new(high, low, -1), new(high, high, -1), new(low, high, -1)]], 2, low, high, new Dictionary<FamilyFaceKey, int>(), null, null);
        var prepared = Cut(new FamilyModel(variables, [], [Box(50, 0, 1), Box(51, 2, 3)]) { Combinations = [new(60, [50, 51])] }, _ => 7);

        Assert.Equal([""], AssertSame(prepared, [(Width, 3)]));
        var mesh = Assert.Single(Assert.Single(ElementMeshes.ComputeShape(prepared, null, new Dictionary<long, double>(), MaterialOf, 0).Elements!).Meshes);
        Assert.Equal(6 * 9, Area(mesh), 1e-9);
    }

    private static double Area(TriangleMesh mesh)
    {
        double[] At(int corner) => [.. mesh.Positions.Skip(3 * mesh.Indices[corner]).Take(3)];
        return Enumerable.Range(0, mesh.Indices.Length / 3).Sum(i =>
        {
            double[] a = At(3 * i), b = At(3 * i + 1), c = At(3 * i + 2);
            double[] p = [b[0] - a[0], b[1] - a[1], b[2] - a[2]], q = [c[0] - a[0], c[1] - a[1], c[2] - a[2]];
            return 0.5 * Math.Sqrt(Math.Pow(p[1] * q[2] - p[2] * q[1], 2) + Math.Pow(p[2] * q[0] - p[0] * q[2], 2) + Math.Pow(p[0] * q[1] - p[1] * q[0], 2));
        });
    }

    // A parameter that shows both forms of a combination shows or hides the combination in the page as in C#.
    [SkippableFact]
    public void ACombinationThatAParameterHidesIsComputedAsInCSharp()
    {
        var model = new FamilyModel(
            [new(0, true), new(1, true), new(0, true), new(1, true), new(0, true), new(1, true), new(2, true), new(3, true)],
            [],
            [
                new(50, [[new(0, 2, 0), new(1, 2, 0), new(1, 3, 0), new(0, 3, 0)]], 2, 4, 5,
                    new Dictionary<FamilyFaceKey, int>(), null, Visible),
                new(51, [[new(6, 2, 0), new(7, 2, 0), new(7, 3, 0), new(6, 3, 0)]], 2, 4, 5,
                    new Dictionary<FamilyFaceKey, int>(), null, Visible),
            ])
        {
            Combinations = [new(60, [50, 51])],
        };
        var prepared = Prepared(model) with { Elements = [60] };

        var codes = AssertSame(prepared, [(Visible, 1)], [(Visible, 0)]);

        Assert.Equal(["", ""], codes);
        Assert.Empty(Assert.Single(ElementMeshes.ComputeShape(prepared, null, new Dictionary<long, double> { [Visible] = 0 },
            MaterialOf, 0).Elements!).Meshes);
    }

    // A square plate with a round void: through it or part of the way, across its edges, and larger than all of it.
    [SkippableFact]
    public void ARoundVoidIsCutOutOfAPlateAsInCSharp()
    {
        var model = new FamilyModel(
            [new(-2, true), new(2, true), new(-2, true), new(2, true), new(0, true), new(0.5, false), new(-0.5, false),
                new(0.5, false), new(0, true), new(1, false), new(-1, true), new(2, true)],
            [new([new(5, 1)], Radius, 1, 0, 70), new([new(6, 1)], Radius, -1, 0, 71), new([new(7, 1)], Radius, 1, 0, 72),
                new([new(9, 1)], Height, 1, 0, 73)],
            [
                new(50, [[new(0, 2, 0), new(1, 2, 0), new(1, 3, 0), new(0, 3, 0)]], 2, 8, 9, new Dictionary<FamilyFaceKey, int>(),
                    null, null),
                new(51, [[new(5, 4, 0), new(6, 4, 0)]], 2, 10, 11, new Dictionary<FamilyFaceKey, int>(), null, null,
                    [[new FamilyArcSegment(4, 4, 7, 1, 0, 2, 12), new FamilyArcSegment(4, 4, 7, 1, 2, 2, 12)]]),
            ])
        {
            Combinations = [new(60, [50, 51]) { Voids = [51] }],
        };

        var codes = AssertSame(Cut(model, _ => 7), [(Radius, 0.5), (Height, 1)], [(Radius, 0.5), (Height, 3)],
            [(Radius, 2.5), (Height, 1)], [(Radius, 3), (Height, 1)]);

        Assert.Equal(["", "", "", ""], codes);
        Assert.Empty(Assert.Single(ElementMeshes.ComputeShape(Cut(model, _ => 7), null,
            new Dictionary<long, double> { [Radius] = 3, [Height] = 1 }, MaterialOf, 0).Elements!).Meshes);
    }

    // A void whose "Cuts Geometry" parameter a type gives zero cuts nothing in it, and a type that gives the parameter no value
    // is refused.
    [SkippableFact]
    public void AVoidThatATypeDoesNotLetCutIsLeftOutAsInCSharp()
    {
        const long Cuts = 80;
        var model = new FamilyModel(
            [new(-2, true), new(2, true), new(-2, true), new(2, true), new(0, true), new(0.5, false), new(-0.5, false),
                new(0.5, false), new(0, true), new(1, false), new(-1, true), new(2, true)],
            [new([new(5, 1)], Radius, 1, 0, 70), new([new(6, 1)], Radius, -1, 0, 71), new([new(7, 1)], Radius, 1, 0, 72),
                new([new(9, 1)], Height, 1, 0, 73)],
            [
                new(50, [[new(0, 2, 0), new(1, 2, 0), new(1, 3, 0), new(0, 3, 0)]], 2, 8, 9, new Dictionary<FamilyFaceKey, int>(),
                    null, null),
                new(51, [[new(5, 4, 0), new(6, 4, 0)]], 2, 10, 11, new Dictionary<FamilyFaceKey, int>(), null, null,
                    [[new FamilyArcSegment(4, 4, 7, 1, 0, 2, 12), new FamilyArcSegment(4, 4, 7, 1, 2, 2, 12)]]),
            ])
        {
            Combinations = [new(60, [50, 51]) { Voids = [51] }],
            VoidCutParameters = new Dictionary<int, long> { [51] = Cuts },
        };
        var prepared = Cut(model, _ => 7);

        var codes = AssertSame(prepared, [(Radius, 0.5), (Height, 1), (Cuts, 1)], [(Radius, 0.5), (Height, 1), (Cuts, 0)],
            [(Radius, 0.5), (Height, 1)]);

        Assert.Equal(["", "", "underdetermined"], codes);
        int Triangles(double cuts) => Assert.Single(ElementMeshes.ComputeShape(prepared, null,
            new Dictionary<long, double> { [Radius] = 0.5, [Height] = 1, [Cuts] = cuts }, MaterialOf, 0).Elements!)
            .Meshes.Sum(mesh => mesh.Indices.Length) / 3;
        // The plate whole is two triangles for each of its six faces.
        Assert.Equal(12, Triangles(0));
        Assert.True(Triangles(1) > 12);
    }

    [SkippableTheory]
    [InlineData(0.5)]
    [InlineData(1.0)]
    public void SwitchingOffTheLastVoidKeepsTheUnionOfTheSolids(double upperStart)
    {
        const long Cuts = 80;
        const double Top = 1.5;
        var model = new FamilyModel(
            [new(0, true), new(3, true), new(2, true), new(1, true), new(upperStart, true), new(Top, true)],
            [], [Box(50, 0, 1, 0, 2, 0, 3), Box(51, 0, 1, 0, 2, 4, 5), Box(52, 0, 3, 0, 3, 0, 5)])
        {
            Combinations = [new(60, [50, 51, 52]) { Voids = [52] }],
            VoidCutParameters = new Dictionary<int, long> { [52] = Cuts },
        };
        var prepared = Cut(model, _ => 7);
        IReadOnlyDictionary<long, double> values = new Dictionary<long, double> { [Cuts] = 0 };
        var computed = ElementMeshes.ComputeShape(prepared, null, values, MaterialOf, ElementMeshes.SmoothFacets);
        Assert.Null(computed.Refusal);
        var (data, _) = FamilyTypeProgram.Describe(prepared, null, [values], MaterialOf, IsMaterial, Scale, ElementMeshes.SmoothFacets);
        var page = Assert.Single(Run(data));
        Assert.Null(page.Refusal);

        var nativeMesh = Assert.Single(Assert.Single(computed.Elements!).Meshes);
        var pageMesh = Assert.Single(Assert.Single(page.Elements!).Meshes);
        AssertUnion(nativeMesh.Positions, nativeMesh.Indices, 1);
        AssertUnion(pageMesh.Positions, pageMesh.Indices, Scale);

        static void AssertUnion(double[] positions, int[] indices, double scale)
        {
            Assert.Equal(9, DrawnVolume(positions, indices) / (scale * scale * scale), Tolerance);
            foreach (var triangle in indices.Chunk(3))
            {
                // The only horizontal faces of the union are the outside caps, not the interface of the boxes.
                double[] z = [.. triangle.Select(vertex => positions[vertex * 3 + 2] / scale)];
                Assert.False(z[0] > Tolerance && z[0] < Top - Tolerance && z.All(height => Math.Abs(height - z[0]) < Tolerance));
            }
        }
    }

    internal static double DrawnVolume(double[] p, int[] indices) => Math.Abs(indices.Chunk(3).Sum(triangle =>
    {
        int i = triangle[0] * 3, j = triangle[1] * 3, k = triangle[2] * 3;
        return (p[i] * (p[j + 1] * p[k + 2] - p[j + 2] * p[k + 1]) - p[i + 1] * (p[j] * p[k + 2] - p[j + 2] * p[k])
            + p[i + 2] * (p[j] * p[k + 1] - p[j + 1] * p[k])) / 6;
    }));

    // A wall of a cut takes the material of the solid it bounds; solids of two materials that overlap there do not tell one.
    [SkippableFact]
    public void TheWallsOfACutThroughTwoMaterialsAreComputedAsInCSharp()
    {
        var model = new FamilyModel(
            [new(0, true), new(4, true), new(0, true), new(4, true), new(0, true), new(1, true), new(1, false), new(2, true),
                new(1.5, true), new(2.5, true), new(-1, true), new(3, true)],
            [new([new(6, 1)], Depth, 1, 0, 70)],
            [
                Box(50, 0, 1, 2, 3, 4, 5), Box(51, 0, 1, 2, 3, 6, 7), Box(52, 8, 9, 8, 9, 10, 11),
            ])
        {
            Combinations = [new(60, [50, 51, 52]) { Voids = [52] }],
        };
        var prepared = Cut(model, element => element == 51 ? 8 : 7);

        var codes = AssertSame(prepared, [(Depth, 1)], [(Depth, 0.5)]);

        Assert.Equal(["", "degenerate-geometry"], codes);
        Assert.Equal([7, 8], Assert.Single(ElementMeshes.ComputeShape(prepared, null, new Dictionary<long, double> { [Depth] = 1 },
            MaterialOf, 0).Elements!).Meshes.Select(mesh => mesh.MaterialId).Order());
    }

    // Two solids that overlap and a void through both that is taken off one of them only.
    [SkippableTheory]
    [InlineData(50, 31)]
    [InlineData(51, 31.5)]
    public void AVoidThatSparesASolidIsComputedAsInCSharp(int spared, double volume)
    {
        var model = new FamilyModel(
            [new(0, true), new(4, true), new(1, true), new(2, true), new(-1, true), new(3, true), new(0.5, true)],
            [], [Box(50, 0, 1, 0, 1, 0, 2), Box(51, 0, 1, 0, 1, 6, 3), Box(52, 2, 3, 2, 3, 4, 5)])
        {
            Combinations = [new(60, [50, 52, 51]) { Voids = [52], Spared = [(spared, 52)] }],
        };
        var prepared = Cut(model, _ => 7);

        Assert.Equal([""], AssertSame(prepared, [(Depth, 1)]));
        var mesh = Assert.Single(Assert.Single(ElementMeshes.ComputeShape(prepared, null, new Dictionary<long, double>(), MaterialOf, 0).Elements!).Meshes);
        Assert.Equal(volume, DrawnVolume(mesh.Positions, mesh.Indices), Tolerance);
    }

    // Two solids of two materials in one place. The narrow void spares the second, the wide one the first: what is left is the first
    // with a hole, and the wall of the hole and the top are of it alone.
    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AMaterialIsNotTakenFromASolidThatIsCutAwayThereAsInCSharp(bool cutFirst)
    {
        var model = new FamilyModel(
            [new(0, true), new(4, true), new(1, true), new(2, true), new(-1, true), new(5, true)],
            [], [Box(50, 0, 1, 0, 1, 0, 2), Box(51, 0, 1, 0, 1, 0, 2), Box(52, 2, 3, 2, 3, 4, 3), Box(53, 4, 5, 4, 5, 4, 3)])
        {
            Combinations = [new(60, cutFirst ? [51, 50, 52, 53] : [50, 51, 52, 53]) { Voids = [52, 53], Spared = [(51, 52), (50, 53)] }],
        };
        var prepared = Cut(model, element => element == 51 ? 8 : 7);

        Assert.Equal([""], AssertSame(prepared, [(Depth, 1)]));
        var mesh = Assert.Single(Assert.Single(ElementMeshes.ComputeShape(prepared, null, new Dictionary<long, double>(), MaterialOf, 0).Elements!).Meshes);
        Assert.Equal(7, mesh.MaterialId);
        Assert.Equal(15, DrawnVolume(mesh.Positions, mesh.Indices), Tolerance);
    }

    // A rod cut by a void next to nothing thinner: what is left of the rod around the void is a skin and no shape.
    [SkippableTheory]
    [InlineData(4e-7)]
    [InlineData(8e-7)]
    public void ACutThatLeavesASkinIsRefusedAsInCSharp(double thinner)
    {
        FamilyVariable[] variables = [new(0, true), new(0.05, true), new(-0.05, true), new(0.05 - thinner, true), new(thinner - 0.05, true), new(-1, true),
            new(0.5, true), new(1, true)];
        FamilyExtrusion Round(int id, int radius, int start, int end) => new(id, [[new(radius, 0, -1), new(radius + 1, 0, -1)]], 2, start, end,
            new Dictionary<FamilyFaceKey, int>(), null, null, [[new(0, 0, radius, 1, 0, 2, 12), new(0, 0, radius, 1, 2, 2, 12)]]);
        var prepared = Cut(new FamilyModel(variables, [], [Round(50, 1, 5, 6), Round(51, 3, 0, 7)]) { Combinations = [new(60, [50, 51]) { Voids = [51] }] }, _ => 7);

        Assert.Equal(["degenerate-geometry"], AssertSame(prepared, [(Width, 3)]));
    }

    // A pocket in the top of one solid under another: its ceiling is a face of the other.
    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACeilingOfACutIsComputedAsInCSharp(bool upperFirst)
    {
        var model = new FamilyModel(
            [new(0, true), new(4, true), new(0, true), new(4, true), new(0, true), new(1, true), new(1, true), new(2, true),
                new(1, true), new(2, true), new(0.5, true), new(1, true)],
            [],
            [Box(50, 0, 1, 2, 3, 4, 5), Box(51, 0, 1, 2, 3, 6, 7), Box(52, 8, 9, 8, 9, 10, 11)])
        {
            Combinations = [new(60, upperFirst ? [51, 50, 52] : [50, 51, 52]) { Voids = [52] }],
        };

        var codes = AssertSame(Cut(model, element => element == 51 ? 8 : 7), new (long Id, double Value)[0]);

        Assert.Equal([""], codes);
    }

    // One void that two combinations hold: a pocket in the top of the plate of each.
    [SkippableFact]
    public void AVoidThatTwoCombinationsHoldCutsTheSolidOfEachAsInCSharp()
    {
        FamilyModel Plates(bool cut) => new(
            [new(0, true), new(4, true), new(0, true), new(4, true), new(0, true), new(1, true), new(6, true), new(10, true),
                new(2, true), new(8, true), new(1, true), new(3, true), new(0.5, true), new(1.5, true)],
            [],
            [Box(50, 0, 1, 2, 3, 4, 5), Box(51, 6, 7, 2, 3, 4, 5), Box(52, 8, 9, 10, 11, 12, 13)])
        {
            Combinations = cut
                ? [new(60, [50, 52]) { Voids = [52] }, new(61, [51, 52]) { Voids = [52] }]
                : [new(60, [50]), new(61, [51])],
        };
        FamilyPreparation Whole(bool cut) => Cut(Plates(cut), _ => 7) with { Elements = [60, 61] };
        int Triangles(bool cut) => ElementMeshes.ComputeShape(Whole(cut), null, new Dictionary<long, double>(), MaterialOf, 0).Elements!
            .Sum(element => element.Meshes.Sum(mesh => mesh.Indices.Length)) / 3;

        var codes = AssertSame(Whole(true), new (long Id, double Value)[0]);

        Assert.Equal([""], codes);
        // The pocket takes the top of each plate and puts its four walls and its floor in its place.
        Assert.True(Triangles(true) > Triangles(false), $"{Triangles(true)} against {Triangles(false)}");
    }

    // A void cut from a plate is required only while a combination that cuts with it is shown.
    [SkippableFact]
    public void AHiddenCutDoesNotRequireItsUnconstrainedVoidAsInCSharp()
    {
        const int Plate = 50, Void = 52;
        FamilyVariable[] variables =
        [
            new(-2, true), new(2, true), new(-2, true), new(2, true), new(0, true), new(2, false),
            new(-1, false), new(1, false), new(-1, false), new(1, false), new(0.5, false), new(1.5, false),
        ];
        var plate = Box(Plate, 0, 1, 2, 3, 4, 5) with { VisibilityParameterId = Visible };
        var cutter = Box(Void, 6, 7, 8, 9, 10, 11);
        var model = new FamilyModel(variables, [new([new(5, 1)], Height, 1, 0, 70)], [plate, cutter])
        {
            Combinations = [new(60, [Plate, Void]) { Voids = [Void] }],
        };
        var prepared = Prepared(model) with { Elements = [60] };

        var codes = AssertSame(prepared, [(Visible, 1), (Height, 2)], [(Visible, 0), (Height, 2)], [(Visible, 0), (Height, 4)]);

        Assert.Equal(["degenerate-geometry", "", ""], codes);
        // The void no relation names stays where it is drawn, which is inside the plate: the cut leaves no outer face.
        Assert.Equal("degenerate-geometry", ElementMeshes.ComputeShape(prepared, null,
            new Dictionary<long, double> { [Visible] = 1, [Height] = 2 }, MaterialOf, 0).Refusal!.Code);
        Assert.Empty(Assert.Single(ElementMeshes.ComputeShape(prepared, null,
            new Dictionary<long, double> { [Visible] = 0, [Height] = 4 }, MaterialOf, 0).Elements!).Meshes);
    }

    // A void shared by two combinations stays required while one of them is shown, and cuts only that one.
    [SkippableFact]
    public void ASharedVoidIsKeptWhileOneOfItsCombinationsIsShownAsInCSharp()
    {
        const long First = 201, Second = 202;
        FamilyVariable[] variables =
        [
            new(0, true), new(4, true), new(0, true), new(4, true), new(0, true), new(1, true),
            new(6, true), new(10, true), new(2, true), new(8, true), new(1, true), new(3, true), new(0.5, true), new(1.5, true),
        ];
        var model = new FamilyModel(variables, [],
        [
            Box(50, 0, 1, 2, 3, 4, 5) with { VisibilityParameterId = First },
            Box(51, 6, 7, 2, 3, 4, 5) with { VisibilityParameterId = Second },
            Box(52, 8, 9, 10, 11, 12, 13),
        ])
        {
            Combinations = [new(60, [50, 52]) { Voids = [52] }, new(61, [51, 52]) { Voids = [52] }],
        };
        var prepared = Cut(model, _ => 7) with { Elements = [60, 61] };

        var codes = AssertSame(prepared, [(First, 1), (Second, 0)], [(First, 0), (Second, 1)], [(First, 0), (Second, 0)]);

        Assert.Equal(["", "", ""], codes);
        Dictionary<int, int> Counts(long first, long second) => ElementMeshes.ComputeShape(prepared, null,
            new Dictionary<long, double> { [First] = first, [Second] = second }, MaterialOf, 0).Elements!
            .ToDictionary(element => element.ElementId, element => element.Meshes.Count);
        Assert.Equal(new Dictionary<int, int> { [60] = 1, [61] = 0 }, Counts(1, 0));
        Assert.Equal(new Dictionary<int, int> { [60] = 0, [61] = 1 }, Counts(0, 1));
        Assert.Equal(new Dictionary<int, int> { [60] = 0, [61] = 0 }, Counts(0, 0));
    }

    // A type shaped as saved that the model cannot compute is the shape the file stores, in the page as in C#, where the types
    // that differ in shape from the saved type are the model's own: a hidden one is empty, a shown one is refused.
    [SkippableFact]
    public void ATypeShapedAsSavedThatTheModelCannotComputeIsTheStoredShapeAsInCSharp()
    {
        // The saved cut is hidden and its void is not held; a type shows it at the same height.
        var hiddenSaved = FamilyCombinationTests.CutDocument(FamilyCombinationTests.CutRecords(constrainedVoid: false, savedHidden: true),
            FamilyCombinationTests.CutTypes(0, (2, 1)), savedHidden: true);
        // The saved cut is visible and so is its void's, which is not held; a type hides it at another height, another shows it.
        var shownSaved = FamilyCombinationTests.CutDocument(
            FamilyCombinationTests.CutRecords(constrainedVoid: false, savedHidden: false, voidBound: true),
            FamilyCombinationTests.CutTypes(1, (3, 0), (3, 1)), savedHidden: false);

        foreach (var (document, expectedCodes) in new[] { (hiddenSaved, new[] { "", "" }), (shownSaved, new[] { "", "", "" }) })
        {
            var indexes = Enumerable.Range(0, expectedCodes.Length).ToList();
            var expected = indexes.Select(index => ElementMeshes.ComputeFamilyType(document, index, smooth: true)).ToList();
            var program = ElementMeshes.BuildFamilyTypeProgram(document, indexes, Scale);
            Assert.True(program.Data != null, program.Refusal?.Detail);

            Assert.Equal(expectedCodes, expected.Select(type => type.Refusal?.Code ?? ""));
            var stored = document.RawData.Family!.Prepared!.StoredShape!.Value!;
            Assert.Equal(expectedCodes.Count(code => code == ""), Compare(expected, Run(program.Data!), "synthetic", stored));
        }
        Assert.Equal(2, FamilyCombinationTests.Highest(Assert.Single(
            ElementMeshes.ComputeFamilyType(hiddenSaved, 1, smooth: true).Elements!)), 9);
        Assert.Equal(2, FamilyCombinationTests.Highest(Assert.Single(
            ElementMeshes.ComputeFamilyType(shownSaved, 0, smooth: true).Elements!)), 9);
        Assert.Empty(Assert.Single(ElementMeshes.ComputeFamilyType(shownSaved, 1, smooth: true).Elements!).Meshes);
    }

    [SkippableFact]
    public void AStoredCutKeepsItsPaintedFloorOnlyAtTheSavedSizeAsInCSharp()
    {
        var records = FamilyCombinationTests.CutRecords(constrainedVoid: true, savedHidden: true) with { HasPaint = true };
        var document = FamilyCombinationTests.CutDocument(records, FamilyCombinationTests.CutTypes(0, (2, 1), (3, 1)),
            savedHidden: true, floorPaint: 401);
        var shown = ElementMeshes.ComputeFamilyType(document, 1, smooth: true);
        var resized = ElementMeshes.ComputeFamilyType(document, 2, smooth: true);
        var meshes = Assert.Single(shown.Elements!).Meshes;
        Assert.Equal(22, Assert.Single(meshes, mesh => mesh.MaterialId == 0).Indices.Length / 3);
        var floor = Assert.Single(meshes, mesh => mesh.MaterialId == 401);
        Assert.Equal(2, floor.Indices.Length / 3);
        Assert.All(floor.Positions.Chunk(3), point => Assert.Equal(1, point[2]));
        Assert.Equal("saved-state-mismatch", resized.Refusal?.Code);

        var program = ElementMeshes.BuildFamilyTypeProgram(document, [1, 2], Scale);
        Assert.Contains(401, program.MaterialIds);
        Assert.Equal(1, Compare([shown, resized], Run(program.Data!), "synthetic", document.RawData.Family!.Prepared!));
    }

    // A row shaped as saved that the model does not compute is the stored shape also beside a row that gives a painted
    // family another finish, which that shape cannot follow: that row keeps the refusal of the model, in the page too.
    [SkippableFact]
    public void ARowWithAnotherFinishDoesNotTakeTheStoredShapeFromTheOtherRows()
    {
        // The cut of a round hole that touches a side is not made with the facets of a smooth shape.
        var records = FamilyCombinationTests.TangentCut();
        records = records with
        {
            HasPaint = true,
            // -1002107 is the material of an element.
            Associations = [.. records.Associations,
                new FamilyAssociation(SyntheticFamily.Extrusion, -1002107, FamilyCombinationTests.FinishParameter)],
        };
        static Parameter Value(long id, StorageType storage, object value) =>
            new() { Id = (int)id, StorageType = storage, Value = value };
        static RvtFamilyType Type(string name, int finish) => new(name,
        [
            Value(100, StorageType.Double, 3.0), Value(101, StorageType.Double, 2.0), Value(201, StorageType.Integer, 1),
            Value(FamilyCombinationTests.FinishParameter, StorageType.ElementId, finish),
        ]);
        var document = FamilyCombinationTests.CutDocument(records, FamilyTypeCatalogTests.Types(Type("saved", 401)),
            savedHidden: false, savedValues: new Dictionary<long, double> { [FamilyCombinationTests.FinishParameter] = 401 },
            materials: [401, 402]);
        var family = document.RawData.Family!;
        RvtFamilyType[] rows = [Type("same", 401), Type("painted", 402)];
        document.RawData.FamilyCatalog = new([.. rows.Select(row => new RvtCatalogType(row.Name, row, null))], null,
            new FamilyData
            {
                Types = FamilyTypeCatalog.Extended(family.Types!, rows), Records = family.Records, Elements = family.Elements,
                ElementRecordsRead = family.ElementRecordsRead,
            },
            [1, 2]);

        var expected = Enumerable.Range(0, 2).Select(row => ElementMeshes.ComputeCatalogType(document, row, smooth: true)).ToList();

        Assert.Null(expected[0].Refusal);
        Assert.NotNull(expected[1].Refusal);
        var program = ElementMeshes.BuildCatalogTypeProgram(document, [0, 1], Scale);
        Assert.True(program.Data != null, program.Refusal?.Detail);
        Assert.Equal(1, Compare(expected, Run(program.Data!), "synthetic",
            document.RawData.FamilyCatalog.Data!.Prepared!.StoredShape!.Value!));
    }

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ThePageUsesEachCatalogueRowsOwnVisibilityAndFinish(bool repaintOnly)
    {
        var (document, _) = FamilySavedShapeTests.Catalogued(
            ",Shown##OTHER##,Cap##OTHER##,Width##LENGTH##FEET\nrepainted,0,Brass,3\nshown,1,Steel,3\nshown,0,Steel,3",
            painted: false, untriangulated: 0, hiddenStyle: FamilySavedShapeTests.OtherMaterial);
        int[] indexes = repaintOnly ? [0] : [0, 1, 2];
        var program = ElementMeshes.BuildCatalogTypeProgram(document, indexes, Scale);
        Assert.True(program.Data != null, program.Refusal?.Detail);
        var page = Run(program.Data!);
        Assert.Null(page[0].Refusal);
        Assert.Equal(12, page[0].Elements!.SelectMany(element => element.Meshes).Sum(mesh => mesh.Indices.Length / 3));
        var expected = indexes.Select(index => ElementMeshes.ComputeCatalogType(document, index, smooth: true)).ToList();
        Assert.Equal(repaintOnly ? 1 : 2, Compare(expected, page, "synthetic", document.RawData.FamilyCatalog!.Data!.Prepared!));
    }

    // The types of a catalogue are computed by the page as by C#, and a refused row is refused there too.
    [SkippableFact]
    public void TheTypesOfACatalogueAreComputedByThePageAsInCSharp()
    {
        var records = FamilyCombinationTests.CutRecords(constrainedVoid: true, savedHidden: false);
        var document = FamilyCombinationTests.CutDocument(records, FamilyCombinationTests.CutTypes(1), savedHidden: false);
        var family = document.RawData.Family!;
        var rows = FamilyCombinationTests.CutTypes(1, (3, 1), (2, 0)).Types.Skip(1).ToList();
        var refused = new RvtFamilyRefusal("catalog-value", "made up");
        document.RawData.FamilyCatalog = new(
            [.. rows.Select(row => new RvtCatalogType(row.Name, row, null)), new RvtCatalogType("bad", null, refused)], null,
            new FamilyData
            {
                Types = FamilyTypeCatalog.Extended(family.Types!, rows), Records = family.Records, Elements = family.Elements,
                ElementRecordsRead = family.ElementRecordsRead,
            },
            [1, 2, -1]);
        var expected = Enumerable.Range(0, 3).Select(row => ElementMeshes.ComputeCatalogType(document, row, smooth: true)).ToList();
        Assert.Equal([null, null, "catalog-value"], expected.Select(type => type.Refusal?.Code));

        var program = ElementMeshes.BuildCatalogTypeProgram(document, [0, 1, 2], Scale);

        Assert.True(program.Data != null, program.Refusal?.Detail);
        var page = Run(program.Data!);
        Assert.Equal("catalog-value", page[2].Refusal?.Code);
        Assert.Equal(2, Compare(expected, page, "synthetic", document.RawData.FamilyCatalog.Data!.Prepared!));
        // A refused row has nothing to compute: its program says why.
        Assert.Equal("catalog-value",
            Assert.Single(Run(ElementMeshes.BuildCatalogTypeProgram(document, [2], Scale).Data!)).Refusal?.Code);
    }

    // A void that a type does not let cut is no part of the combination in that type, the saved type included: the shape of the saved
    // type is then the solid whole, and the page agrees with C#.
    [SkippableTheory]
    [InlineData(1)]
    [InlineData(0)]
    public void TheCutOfAVoidThatATypeLetsCutIsComputedAsInCSharp(int savedCuts)
    {
        var records = FamilyCombinationTests.CutWithCutsParameter();
        var types = FamilyCombinationTests.CutTypesWithCuts(savedCuts, (3, 0), (3, 1), (2, 1 - savedCuts));
        var saved = new Dictionary<long, double> { [Width] = 3, [Height] = 2, [Visible] = 1, [FamilyCombinationTests.CutsParameter] = savedCuts };
        var document = FamilyCombinationTests.CutDocument(records, types, savedHidden: false, savedValues: saved, voidCuts: savedCuts != 0);

        var expected = Enumerable.Range(0, 4).Select(index => ElementMeshes.ComputeFamilyType(document, index, smooth: true)).ToList();

        Assert.All(expected, type => Assert.True(type.Refusal == null, type.Refusal?.Detail));
        int Triangles(int index) => Assert.Single(expected[index].Elements!).Meshes.Sum(mesh => mesh.Indices.Length) / 3;
        // The solid whole has fewer faces than the solid with the void cut out of it.
        Assert.True(Triangles(1) < Triangles(2));
        // At the height 2 the saved type and the last one give opposite settings: the one that cuts has more faces.
        Assert.Equal(savedCuts == 0, Triangles(0) < Triangles(3));
        Assert.NotEqual(Triangles(0), Triangles(3));

        var program = ElementMeshes.BuildFamilyTypeProgram(document, [0, 1, 2, 3], Scale);
        Assert.True(program.Data != null, program.Refusal?.Detail);
        Assert.Equal(4, Compare(expected, Run(program.Data!), "synthetic", document.RawData.Family!.Prepared!));
    }

    [SkippableFact]
    public void AStoredNotchWithItsVoidDisabledIsKeptButCannotBeResized()
    {
        var records = FamilyCombinationTests.CutWithCutsParameter();
        var types = FamilyCombinationTests.CutTypesWithCuts(0, (3, 0));
        // The file stores a corner notch despite the saved type disabling the void. It has the same bounds as the whole box.
        var document = FamilyCombinationTests.CutDocument(records, types, savedHidden: false, voidCuts: true);

        var saved = ElementMeshes.ComputeFamilyType(document, 0, smooth: true);
        var resized = ElementMeshes.ComputeFamilyType(document, 1, smooth: true);
        var program = ElementMeshes.BuildFamilyTypeProgram(document, [0, 1], Scale);
        Assert.True(program.Data != null, program.Refusal?.Detail);
        var page = Run(program.Data!);
        Assert.Equal(2, page.Count);

        Assert.Null(saved.Refusal);
        Assert.Null(page[0].Refusal);
        var nativeMesh = Assert.Single(Assert.Single(saved.Elements!).Meshes);
        var pageMesh = Assert.Single(Assert.Single(page[0].Elements!).Meshes);
        Assert.Equal(5.25, DrawnVolume(nativeMesh.Positions, nativeMesh.Indices), Tolerance);
        Assert.Equal(5.25, DrawnVolume(pageMesh.Positions, pageMesh.Indices) / (Scale * Scale * Scale), 1e-6);
        Assert.Equal("saved-state-mismatch", resized.Refusal?.Code);
        Assert.Equal(resized.Refusal, page[1].Refusal);
        Assert.Null(resized.Elements);
        Assert.Null(page[1].Elements);
    }

    [SkippableTheory]
    [InlineData(0, true, false, "saved-state-mismatch")]
    [InlineData(1, true, false, "")]
    [InlineData(0, false, false, "")]
    [InlineData(0, true, true, "saved-state-mismatch")]
    [InlineData(1, true, true, "")]
    [InlineData(0, false, true, "")]
    public void AnOpenRoundNotchIsCheckedAgainstTheSavedCutSwitch(int savedCuts, bool storedCut, bool withCorner, string resizedRefusal)
    {
        var records = FamilyCombinationTests.RoundNotchWithCutsParameter(withCorner);
        var types = FamilyCombinationTests.CutTypesWithCuts(savedCuts, (3, savedCuts));
        var document = FamilyCombinationTests.CutDocument(records, types, savedHidden: false, voidCuts: storedCut);
        var joined = document.RawData.Elements.Single(element => element.UniqueId == "combination").Geometry!.Faces;
        // The cylinder reaches both caps and opens through the side: there is no inner loop to witness the cut.
        Assert.All(joined, face => Assert.True(face.InnerVertices is not { Count: > 0 }));
        var notch = joined.Where(face => Math.Abs(face.Normal[2]) < Tolerance && face.OuterVertices!.Any(point =>
            point[0] is > -1.5 + Tolerance and < -1 && Math.Abs(point[1]) < 0.5 - Tolerance)).ToList();
        Assert.Equal(storedCut, notch.Count > 0);
        foreach (var facet in notch) facet.CurvedSurface = true;

        var saved = ElementMeshes.ComputeFamilyType(document, 0, smooth: true);
        var resized = ElementMeshes.ComputeFamilyType(document, 1, smooth: true);
        var program = ElementMeshes.BuildFamilyTypeProgram(document, [0, 1], Scale);
        Assert.True(program.Data != null, program.Refusal?.Detail);
        var page = Run(program.Data!);
        Assert.Equal(2, page.Count);

        Assert.Null(saved.Refusal);
        Assert.Null(page[0].Refusal);
        var nativeMesh = Assert.Single(Assert.Single(saved.Elements!).Meshes);
        var pageMesh = Assert.Single(Assert.Single(page[0].Elements!).Meshes);
        // A computed cut uses finer facets than the stored semicircle, which removes 0.1875 cubic feet.
        double volume = (!storedCut ? 6 : savedCuts == 0 ? 5.8125 : 6 - Math.PI / 16) - (withCorner ? 0.75 : 0);
        double tolerance = savedCuts == 0 ? 1e-6 : 1e-4;
        Assert.Equal(volume, DrawnVolume(nativeMesh.Positions, nativeMesh.Indices), tolerance);
        Assert.Equal(volume, DrawnVolume(pageMesh.Positions, pageMesh.Indices) / (Scale * Scale * Scale), tolerance);
        Assert.Equal(resizedRefusal, resized.Refusal?.Code ?? "");
        Assert.Equal(resized.Refusal, page[1].Refusal);
        if (resizedRefusal != "")
        {
            Assert.Null(resized.Elements);
            Assert.Null(page[1].Elements);
        }
        else
        {
            Assert.Equal(3, FamilyCombinationTests.Highest(Assert.Single(resized.Elements!)), 9);
            Assert.Equal(3 * Scale, Assert.Single(Assert.Single(page[1].Elements!).Meshes).Positions.Chunk(3).Max(point => point[2]), 9);
        }
    }

    [SkippableTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void AStoredCylinderCanBeResizedWithCoplanarSubdivisions(bool triangulate, bool splitDiagonal)
    {
        var types = FamilyCombinationTests.CutTypesWithCuts(0, (3, 0));
        foreach (var type in types.Types) type.Parameters.Single(parameter => parameter.Id == Width).Value = 2.0;
        var document = FamilyCombinationTests.CutDocument(FamilyCombinationTests.CylinderWithDisabledVoid(),
            types, savedHidden: false, voidCuts: false);
        var joined = document.RawData.Elements.Single(element => element.UniqueId == "combination").Geometry!.Faces;
        var sides = joined.Where(face => Math.Abs(face.Normal[2]) < Tolerance).ToList();
        Assert.NotEmpty(sides);
        foreach (var side in sides)
        {
            side.CurvedSurface = true;
            var corners = side.OuterVertices!;
            Assert.Equal(4, corners.Count);
            if (!triangulate) continue;
            joined.Remove(side);
            void Triangle(double[] a, double[] b, double[] c)
            {
                var triangle = side.Copy();
                triangle.OuterVertices = [a, b, c];
                joined.Add(triangle);
            }
            Triangle(corners[0], corners[1], corners[2]);
            if (splitDiagonal)
            {
                double[] midpoint = [.. corners[0].Zip(corners[2], (a, b) => (a + b) / 2)];
                Triangle(corners[0], midpoint, corners[3]);
                Triangle(midpoint, corners[2], corners[3]);
            }
            else Triangle(corners[0], corners[2], corners[3]);
        }

        var resized = ElementMeshes.ComputeFamilyType(document, 1, smooth: true);
        var program = ElementMeshes.BuildFamilyTypeProgram(document, [1], Scale);
        Assert.True(program.Data != null, program.Refusal?.Detail);
        var page = Assert.Single(Run(program.Data!));

        Assert.Null(resized.Refusal);
        Assert.Null(page.Refusal);
        Assert.Equal(3, FamilyCombinationTests.Highest(Assert.Single(resized.Elements!)), 9);
        Assert.Equal(3 * Scale, Assert.Single(Assert.Single(page.Elements!).Meshes).Positions.Chunk(3).Max(point => point[2]), 9);
    }

    // A painted solid under a material parameter, with a void that the saved type does not let cut: the file stores the solids joined
    // without it, the saved type is that shape, and no type is refused for the paint.
    [SkippableFact]
    public void ThePaintedCutOfAVoidThatTheSavedTypeDoesNotLetCutIsComputedAsInCSharp()
    {
        const int Concrete = 401, Steel = 402, Paint = 403;
        var records = FamilyCombinationTests.PaintedCutWithCutsParameter(Paint);
        var types = FamilyCombinationTests.CutTypesWithFinishAndCuts(Concrete, 0, (3, Steel, 0), (3, Steel, 1), (2, Concrete, 1));
        var saved = new Dictionary<long, double>
        {
            [Width] = 3, [Height] = 2, [Visible] = 1, [Finish] = Concrete, [FamilyCombinationTests.CutsParameter] = 0,
        };
        var document = FamilyCombinationTests.CutDocument(records, types, savedHidden: false, savedValues: saved,
            materials: [Concrete, Steel, Paint], voidCuts: false);

        var expected = Enumerable.Range(0, 4).Select(index => ElementMeshes.ComputeFamilyType(document, index, smooth: true)).ToList();

        Assert.All(expected, type => Assert.True(type.Refusal == null, type.Refusal?.Detail));
        int Triangles(int index) => Assert.Single(expected[index].Elements!).Meshes.Sum(mesh => mesh.Indices.Length) / 3;
        Assert.True(Triangles(0) < Triangles(3));
        var program = ElementMeshes.BuildFamilyTypeProgram(document, [0, 1, 2, 3], Scale);
        Assert.True(program.Data != null, program.Refusal?.Detail);
        Assert.Equal(4, Compare(expected, Run(program.Data!), "synthetic", document.RawData.Family!.Prepared!));
    }

    // A saved type that gives the parameter of a void no value cannot say whether the void cuts: nothing is computed.
    [SkippableFact]
    public void ASavedTypeThatGivesTheParameterOfAVoidNoValueIsRefused()
    {
        var records = FamilyCombinationTests.CutWithCutsParameter();
        var types = FamilyCombinationTests.CutTypesWithCuts(1, (3, 0));
        var withoutCuts = new Dictionary<long, double> { [Width] = 3, [Height] = 2, [Visible] = 1 };
        var document = FamilyCombinationTests.CutDocument(records, types, savedHidden: false, savedValues: withoutCuts);

        // The saved values are read from the type itself: take the parameter off it.
        var stripped = new RvtFamilyTypes(0, [.. types.Types.Select(type => new RvtFamilyType(type.Name,
                [.. type.Parameters.Where(parameter => parameter.Id != (int)FamilyCombinationTests.CutsParameter)]))])
        {
            StoredAlike = types.StoredAlike, AlikeSaved = types.AlikeSaved,
        };
        var cut = FamilyCombinationTests.CutDocument(records, stripped, savedHidden: false, savedValues: withoutCuts);

        // The saved type itself is the shape the file stores; a type that differs in size is not computed.
        Assert.Null(ElementMeshes.ComputeFamilyType(cut, 0).Refusal);
        var resized = ElementMeshes.ComputeFamilyType(cut, 1);
        Assert.Equal("underdetermined", resized.Refusal?.Code);
        Assert.Equal(FamilyCombinationTests.CutsParameter.ToString(), resized.Refusal!.Detail);
        // With the value, the same family is computed.
        Assert.True(ElementMeshes.ComputeFamilyType(document, 0).Refusal == null);

        // Only the saved type lacks it: the types that give it are not computed against a saved type that may have cut or not.
        var savedOnly = new RvtFamilyTypes(0, [.. types.Types.Select((type, index) => index > 0 ? type : new RvtFamilyType(type.Name,
                [.. type.Parameters.Where(parameter => parameter.Id != (int)FamilyCombinationTests.CutsParameter)]))])
        {
            StoredAlike = types.StoredAlike, AlikeSaved = types.AlikeSaved,
        };
        var partial = FamilyCombinationTests.CutDocument(records, savedOnly, savedHidden: false, savedValues: withoutCuts);
        Assert.Equal("underdetermined", ElementMeshes.ComputeFamilyType(partial, 1).Refusal?.Code);    }

    // Paint on a solid goes to the cut it is joined into, and a material parameter does not take it off: the cut of a family with
    // paint and a shared material parameter is computed in every type, the painted face keeping its paint, as it is without the
    // paint check. Paint on the cut itself is no paint of a solid, and nothing here says where it lies: nothing is computed.
    [SkippableFact]
    public void TheCutOfAPaintedSolidUnderAMaterialParameterIsComputedAsInCSharp()
    {
        const int Concrete = 401, Steel = 402, Paint = 403, Other = 404;
        var records = FamilyCombinationTests.PaintedCutRecords(Paint);
        var types = FamilyCombinationTests.CutTypesWithFinish(Concrete, (3, Steel), (2, Steel));
        var saved = new Dictionary<long, double> { [Width] = 3, [Height] = 2, [Visible] = 1, [Finish] = Concrete };
        var document = FamilyCombinationTests.CutDocument(records, types, savedHidden: false, savedValues: saved,
            materials: [Concrete, Steel, Paint]);

        var expected = Enumerable.Range(0, 3).Select(index => ElementMeshes.ComputeFamilyType(document, index, smooth: true)).ToList();

        Assert.All(expected, type => Assert.True(type.Refusal == null, type.Refusal?.Detail));
        foreach (var (type, solid) in expected.Zip(new[] { Concrete, Steel, Steel }))
        {
            var meshes = Assert.Single(type.Elements!).Meshes;
            // The bottom of the lower box, its face at the start, is painted; every other face has what the parameter gives.
            var floor = Assert.Single(meshes, mesh => mesh.MaterialId == Paint);
            Assert.Equal(2, floor.Indices.Length / 3);
            Assert.All(floor.Positions.Chunk(3), point => Assert.Equal(-1, point[2]));
            Assert.All(meshes.Where(mesh => mesh.MaterialId != Paint), mesh => Assert.Equal(solid, mesh.MaterialId));
        }
        var program = ElementMeshes.BuildFamilyTypeProgram(document, [0, 1, 2], Scale);
        Assert.True(program.Data != null, program.Refusal?.Detail);
        Assert.Contains(Paint, program.MaterialIds);
        Assert.Equal(3, Compare(expected, Run(program.Data!), "synthetic", document.RawData.Family!.Prepared!));

        // The floor of the cut is painted in the file and no solid has that paint: the shape the cut takes from its solids is not
        // the stored one, and no type is computed.
        var painted = FamilyCombinationTests.CutDocument(records, types, savedHidden: false, floorPaint: Other, savedValues: saved,
            materials: [Concrete, Steel, Paint]);
        Assert.All(Enumerable.Range(0, 3), index =>
            Assert.Equal("saved-state-mismatch", ElementMeshes.ComputeFamilyType(painted, index, smooth: true).Refusal?.Code));
        Assert.Equal("saved-state-mismatch", ElementMeshes.BuildFamilyTypeProgram(painted, [0, 1, 2], Scale).Refusal?.Code);
    }

    // The page is given the shape the file stores only where a type may need it: one shaped as saved that the model refuses, or
    // that shows what the saved type does not.
    [Fact]
    public void ThePageIsGivenTheStoredShapeOnlyWhereATypeMayNeedIt()
    {
        static bool Stored(RvtDocument document, int types) =>
            JsonNode.Parse(ElementMeshes.BuildFamilyTypeProgram(document, [.. Enumerable.Range(0, types)], Scale).Data!)!
                .AsObject().ContainsKey("stored");
        var records = FamilyCombinationTests.CutRecords(constrainedVoid: true, savedHidden: false);

        // The model computes each type, and no type shows a form the saved type does not.
        Assert.False(Stored(FamilyCombinationTests.CutDocument(records, FamilyCombinationTests.CutTypes(1, (3, 1), (2, 1)),
            savedHidden: false), 3));
        // A type that shows what the saved type hides may be one the model cannot compute.
        Assert.True(Stored(FamilyCombinationTests.CutDocument(records, FamilyCombinationTests.CutTypes(0, (2, 1)),
            savedHidden: true), 2));
        // A void no relation names stays as drawn: the saved type is computed, and no type needs the stored shape.
        Assert.False(Stored(FamilyCombinationTests.CutDocument(
            FamilyCombinationTests.CutRecords(constrainedVoid: false, savedHidden: false), FamilyCombinationTests.CutTypes(1, (2, 1)),
            savedHidden: false), 2));
    }

    [SkippableFact]
    public void ATangentCutThatFailsOnlyWhenSmoothKeepsTheStoredFacesOnThePage()
    {
        var document = FamilyCombinationTests.CutDocument(FamilyCombinationTests.TangentCut(),
            FamilyCombinationTests.CutTypes(1, (2, 1)), savedHidden: false);
        var smooth = ElementMeshes.ComputeFamilyType(document, 1, smooth: true);
        Assert.Equal(64, Assert.Single(smooth.Elements!).Meshes.Sum(mesh => mesh.Indices.Length / 3));
        var program = ElementMeshes.BuildFamilyTypeProgram(document, [1], Scale);
        var stored = document.RawData.Family!.Prepared!.StoredShape!.Value!;
        Assert.Equal(1, Compare([smooth], Run(program.Data!), "synthetic", stored));
    }

    // A thin round hole that touches a side from inside is not closed as cut, and is refused; a wide one is computed.
    [SkippableFact]
    public void AHoleThatTouchesASideIsComputedOrRefusedAsInCSharp()
    {
        var model = new FamilyModel(
            [new(0, true), new(4, true), new(0, true), new(4, true), new(0.5, false), new(1, false), new(0, true), new(0.5, false),
                new(2, true), new(0, true), new(1, true), new(-1, true), new(2, true)],
            [new([new(4, 1)], Radius, 1, 0, 70), new([new(5, 1)], Radius, 2, 0, 71), new([new(7, 1)], Radius, 1, 0, 72)],
            [
                Box(50, 0, 1, 2, 3, 9, 10),
                new(51, [[new(5, 8, 0), new(6, 8, 0)]], 2, 11, 12, new Dictionary<FamilyFaceKey, int>(), null, null,
                    [[new FamilyArcSegment(4, 8, 7, 1, 0, 2, 12), new FamilyArcSegment(4, 8, 7, 1, 2, 2, 12)]]),
            ])
        {
            Combinations = [new(60, [50, 51]) { Voids = [51] }],
        };

        var codes = AssertSame(Cut(model, _ => 7), [(Radius, 0.02)], [(Radius, 0.5)]);

        Assert.Equal(["degenerate-geometry", ""], codes);
    }

    // A blind round hole along x as wide as the plate is thick: it touches two faces along lines that part nothing off them.
    [SkippableFact]
    public void ABlindHoleThatTouchesTwoFacesIsComputedAsInCSharp()
    {
        var model = new FamilyModel(
            [new(0, true), new(3, true), new(0, true), new(3, true), new(0, true), new(1, true), new(0.5, true), new(2, true),
                new(1.5, true), new(0.5, true), new(1, true), new(0.5, true), new(0.5, true)],
            [],
            [
                Box(50, 0, 1, 2, 3, 4, 5),
                new(51, [[new(6, 8, 11), new(6, 9, 11)]], 0, 6, 7, new Dictionary<FamilyFaceKey, int>(), null, null,
                    [[new FamilyArcSegment(10, 11, 12, 1, 0, 2, 12), new FamilyArcSegment(10, 11, 12, 1, 2, 2, 12)]]),
            ])
        {
            Combinations = [new(60, [50, 51]) { Voids = [51] }],
        };

        var codes = AssertSame(Cut(model, _ => 7), new (long Id, double Value)[0]);

        Assert.Equal([""], codes);
    }

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACutOfARevolutionIsComputedAsInCSharp(bool turnedIsTheVoid)
    {
        var tube = Tube();
        var model = tube with
        {
            Variables = [.. tube.Variables, new(0.6, true), new(3, true), new(-0.2, true), new(0.2, true), new(0.8, true), new(1.2, true)],
            Extrusions = [Box(51, 9, 10, 11, 12, 13, 14)],
            Combinations = [new(60, [50, 51]) { Voids = [turnedIsTheVoid ? 50 : 51] }],
        };

        var codes = AssertSame(Cut(model, _ => 7), [(Width, 2), (Height, 2)], [(Width, 2.5), (Height, 1.75)]);

        Assert.Equal(["", ""], codes);
    }

    [SkippableFact]
    public void CircleCapsLookingOutAreComputedAsInCSharp()
    {
        var model = Model(SyntheticArcs.Disc());

        var codes = AssertSame(Prepared(model), [(Height, 2), (Diameter, 2)], [(Height, 3), (Diameter, 3)]);

        Assert.Equal(["", ""], codes);
    }

    // The ends of a sweep that the file has turned inward are turned out for a cut.
    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACutOfASweepIsComputedAsInCSharp(bool capsTurned)
    {
        var sweep = SyntheticSweep.Built(SyntheticSweep.Pi());
        int first = sweep.Variables.Count;
        var model = sweep with
        {
            Variables = [.. sweep.Variables, new(-0.2, true), new(0.2, true), new(-1, true), new(1, true), new(1.7, true), new(2.3, true)],
            Sweeps = [sweep.Sweeps[0] with { CapsTurned = capsTurned ? FamilyEnds.Both : FamilyEnds.None }],
            Extrusions = [Box(99, first, first + 1, first + 2, first + 3, first + 4, first + 5)],
            Combinations = [new(60, [SyntheticSweep.Sweep, 99]) { Voids = [99] }],
        };

        var codes = AssertSame(Cut(model, _ => 7), [(Width, 2), (Height, 2), (Depth, 0.2)], [(Width, 3), (Height, 3), (Depth, 0.2)]);

        Assert.Equal(["", ""], codes);
    }

    // A box from the variables of its two sides along each axis.
    private static FamilyExtrusion Box(int id, int x0, int x1, int y0, int y1, int z0, int z1) =>
        new(id, [[new(x0, y0, z0), new(x1, y0, z0), new(x1, y1, z0), new(x0, y1, z0)]], 2, z0, z1,
            new Dictionary<FamilyFaceKey, int>(), null, null);

    // The model with every stored face of a form giving it the material the form is given, and the combination as its one element.
    internal static FamilyPreparation Cut(FamilyModel model, Func<int, int> material)
    {
        var prepared = Prepared(model);
        return prepared with
        {
            Faces = prepared.Faces!.ToDictionary(pair => pair.Key,
                pair => new GeoFace([0, 0, 0], [0, 0, 1]) { NestedRenderStyleId = material(pair.Key.ElementId) }),
            Elements = [60],
        };
    }

    // The instance stands at the height of one parameter; the other is what it takes, and the file stores it for the value 1.
    [SkippableFact]
    public void AnInstanceTakenFromTheFileIsMovedAsInCSharp()
    {
        // The unlocked height measurement yields to the offset from the moving work plane.
        var model = new FamilyModel([new(0, true), new(0, true), new(1, false), new(1, false)],
            [new([new(3, 1)], Height, 1, 0, 70), new([new(2, 1)], null, 1, 1, 71, IsWeak: true),
                new([new(2, 1), new(3, -1)], null, 1, 0, 80, IsWeak: true, WorkPlane: true)], [])
        {
            Placements = [new(80, 61, 61, [0, 1, 2], [[1, 0, 0], [0, 1, 0], [0, 0, 1]], Visible)],
        };
        var held = new GeoFace([0, 0, 1], [0, 0, 1])
        {
            OuterVertices = [[0, 0, 1], [1, 0, 1], [1, 1, 1], [0, 1, 1]], RenderStyleId = 7,
        };
        var why = new RvtFamilyRefusal("unsupported-construct", "nested family 5: forms that a parameter hides");
        var prepared = new FamilyPreparation(model, new Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace>(), [80], null)
        {
            Carried = new Dictionary<int, CarriedInstance> { [80] = new([held], new Dictionary<long, double?> { [Width] = 1 }, why) },
        };

        var codes = AssertSame(prepared, [(Height, 1), (Width, 1), (Visible, 1)], [(Height, 3), (Width, 1), (Visible, 1)],
            [(Height, 3), (Width, 2), (Visible, 1)], [(Height, 3), (Width, 2), (Visible, 0)]);

        Assert.Equal(["", "", "unsupported-construct", ""], codes);
        var moved = ElementMeshes.ComputeShape(prepared, null,
            new Dictionary<long, double> { [Height] = 3, [Width] = 1, [Visible] = 1 }, MaterialOf, 0);
        var mesh = Assert.Single(Assert.Single(moved.Elements!).Meshes);
        Assert.Equal(7, mesh.MaterialId);
        Assert.All(Enumerable.Range(0, mesh.Positions.Length / 3), i => Assert.Equal(3, mesh.Positions[3 * i + 2], 1e-12));
    }

    // A form of a family whose types differ only in its material is taken as the file stores it, with the material of the type;
    // one that is no material leaves the face what gives it one without its own, here the style of its geometry.
    [SkippableFact]
    public void AnInstanceTakenFromTheFileTakesTheMaterialOfTheTypeAsInCSharp()
    {
        const long finish = 300;
        var model = new FamilyModel([new(0, true)], [], [])
        {
            Placements = [new(80, 0, 0, [0, 0, 0], [[1, 0, 0], [0, 1, 0], [0, 0, 1]], null)],
        };
        var held = new GeoFace([0, 0, 1], [0, 0, 1])
        {
            OuterVertices = [[0, 0, 1], [1, 0, 1], [1, 1, 1], [0, 1, 1]], RenderStyleId = 7, GeometryStyle = 5,
        };
        var prepared = new FamilyPreparation(model, new Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace>(), [80], null)
        {
            Carried = new Dictionary<int, CarriedInstance>
            {
                [80] = new([held], new Dictionary<long, double?>(), new RvtFamilyRefusal("unsupported-construct", "element 80"))
                {
                    Material = finish,
                },
            },
        };

        var codes = AssertSame(prepared, [(finish, 7)], [(finish, 8)], [(finish, -1)], []);

        Assert.Equal(["", "", "", "underdetermined"], codes);
        int Drawn(double value) => Assert.Single(Assert.Single(ElementMeshes.ComputeShape(prepared, null,
            new Dictionary<long, double> { [finish] = value }, MaterialOf, 0).Elements!).Meshes).MaterialId;
        Assert.Equal([8, 9], [Drawn(8), Drawn(-1)]);
    }

    // An instance that is not computed and that the saved type hides is kept without faces, for the number that hides it.
    [SkippableFact]
    public void AnInstanceThatOnlyOtherTypesShowRefusesThemAsInCSharp()
    {
        var model = new FamilyModel([new(0, true)], [], [])
        {
            Placements = [new(80, 61, 61, [0, 0, 0], [[1, 0, 0], [0, 1, 0], [0, 0, 1]], Visible)],
        };
        var prepared = new FamilyPreparation(model, new Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace>(), [80], null)
        {
            Carried = new Dictionary<int, CarriedInstance>
            {
                [80] = new([], new Dictionary<long, double?> { [Visible] = 0 },
                    new RvtFamilyRefusal("unsupported-construct", "nested family 5: 2 types")),
            },
        };

        var codes = AssertSame(prepared, [(Visible, 0)], [(Visible, 1)]);

        Assert.Equal(["", "unsupported-construct"], codes);
    }

    // An array of three members along x at 0, 1 and 2, the third kept at the spacing of the first two, whose count a parameter
    // gives. Its members are instances taken from the file, the stored count of them: a type of fewer has no members beyond its
    // count, one of more, or of fewer than two, is refused. An array that holds its last member spreads the others between the
    // first and that one: only the stored count keeps them where the file has them.
    [SkippableTheory]
    [InlineData(false, 0.5, new[] { "", "", "", "unsupported-construct" })]
    // Members that do not draw alike give nothing to add one of.
    [InlineData(false, 0.75, new[] { "", "", "unsupported-construct", "unsupported-construct" })]
    [InlineData(true, 0.5, new[] { "", "unsupported-construct", "unsupported-construct", "unsupported-construct" })]
    public void TheMembersOfAnArrayAreThoseOfItsCountAsInCSharp(bool lastHeld, double lastWidth, string[] expected)
    {
        const long count = 300;
        var model = new FamilyModel([new(0, true), new(1, true), new(2, false)], [new([new(0, -1), new(1, 2), new(2, -1)], null, 1, 0, 95)], [])
        {
            Placements = [.. Enumerable.Range(0, 3).Select(index => new FamilyPlacement(80 + index, 61, 61, [index, 0, 0],
                [[1, 0, 0], [0, 1, 0], [0, 0, 1]], null) { Array = new(90, count, index, 3, lastHeld) })],
        };
        double Width(int at) => at == 2 ? lastWidth : 0.5;
        GeoFace Held(int at) => new([at, 0, 1], [0, 0, 1])
        {
            OuterVertices = [[at, 0, 1], [at + Width(at), 0, 1], [at + Width(at), 0.5, 1], [at, 0.5, 1]], RenderStyleId = 7,
        };
        var why = new RvtFamilyRefusal("unsupported-construct", "nested family 5: forms that a parameter hides");
        var prepared = new FamilyPreparation(model, new Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace>(), [80, 81, 82], null)
        {
            Carried = Enumerable.Range(0, 3).ToDictionary(index => 80 + index,
                index => new CarriedInstance([Held(index)], new Dictionary<long, double?>(), why)),
        };

        var codes = AssertSame(prepared, [(count, 3)], [(count, 2)], [(count, 4)], [(count, 1)]);

        Assert.Equal(expected, codes);
        var two = ElementMeshes.ComputeShape(prepared, null, new Dictionary<long, double> { [count] = 2 }, MaterialOf, 0);
        if (!lastHeld) Assert.Equal([1, 1, 0], two.Elements!.Select(element => element.Meshes.Count));
        // The fourth member is the second moved on by two steps.
        if (!lastHeld && lastWidth == 0.5)
        {
            var four = ElementMeshes.ComputeShape(prepared, null, new Dictionary<long, double> { [count] = 4 }, MaterialOf, 0);
            var second = four.Elements![1].Meshes;
            Assert.Equal([1, 2, 1], four.Elements.Select(element => element.Meshes.Count));
            Assert.Equal(second[0].Positions.Select((value, at) => at % 3 == 0 ? value + 2 : value), second[1].Positions);
        }
    }

    // The types of a document of a family with a cut form, in the script and in C#: the refusals, the elements and the triangles.
    private static string[] AssertSameCut(RvtDocument document)
    {
        var indexes = Enumerable.Range(0, document.FamilyTypes!.Types.Count).ToList();
        var expected = indexes.Select(index => ElementMeshes.ComputeFamilyType(document, index, smooth: true)).ToList();
        var program = ElementMeshes.BuildFamilyTypeProgram(document, indexes, Scale);
        Assert.NotNull(program.Data);
        Compare(expected, Run(program.Data), "cut form", document.RawData.Family!.Prepared!);
        using var data = System.Text.Json.JsonDocument.Parse(program.Data);
        Assert.True(data.RootElement.GetProperty("model").TryGetProperty("cutForms", out _));
        return expected.Select(type => type.Refusal?.Code ?? "").ToArray();
    }

    [SkippableFact]
    public void AFamilyThatDrawsNothingIsEmptyOnThePageToo()
    {
        var document = FamilyEmptyContentTests.Drawing();
        var expected = new[] { 0, 1 }.Select(index => ElementMeshes.ComputeFamilyType(document, index, smooth: true)).ToList();

        var program = ElementMeshes.BuildFamilyTypeProgram(document, [0, 1], Scale);

        Assert.Null(program.Refusal);
        Compare(expected, Run(program.Data!), "nothing drawn", document.RawData.Family!.Prepared!);
    }

    // The size of the void of the instance a type gives, and a type that gives it none: the void has no extent.
    [SkippableFact]
    public void ACutOfAVoidThatTheTypeSizesIsComputedAsInCSharp()
    {
        var codes = AssertSameCut(CutterWorld.Document(new CutterOptions(), CutterWorld.Type(3), CutterWorld.Type(2), CutterWorld.Type(1),
            CutterWorld.Type(0), CutterWorld.Type(-1), CutterWorld.Type(1e5), CutterWorld.Type(1e7), CutterWorld.Type(1e10)));

        // The voids of the last two reach further than any model does: the page is not asked to join them (it would not end).
        Assert.Equal(["", "", "", "degenerate-geometry", "degenerate-geometry", "", "unsupported-construct", "unsupported-construct"], codes);
    }

    [SkippableFact]
    public void VoidsThatLeaveNothingOfTheCutFormAreRefusedOnThePageToo()
    {
        var codes = AssertSameCut(CutterWorld.Document(new CutterOptions { Xs = [0], Y = 0, Z = 0, Size = 2 },
            CutterWorld.Type(2), CutterWorld.Type(4)));

        Assert.Equal(["", "degenerate-geometry"], codes);
    }

    [SkippableFact]
    public void ACutUsesTheSignedInstanceOffsetFromANonzeroLevelOnThePageToo()
    {
        double[] offsets = [0.25, 1, -0.125];
        var document = CutterWorld.Document(new CutterOptions { Raised = true, LevelHeight = 0.25 },
            [.. offsets.Select(offset => CutterWorld.Type(3, raise: offset))]);

        for (int i = 0; i < offsets.Length; i++)
        {
            var computed = ElementMeshes.ComputeFamilyType(document, i, smooth: true);
            Assert.Equal(6 - 1.5 * 0.75 * (2 - (0.25 + offsets[i])), ClosedSolid.Volume(CutterWorld.Drawn(computed)), 1e-9);
        }
        Assert.Equal(["", "", ""], AssertSameCut(document));
    }

    // Three members are stored: a type gives fewer, as many, more (the ones beyond stand along the line of the first two), and
    // counts that cannot be extended to are refused before any member is placed.
    [SkippableFact]
    public void ACutByAnArrayOfInstancesIsComputedAsInCSharp()
    {
        var types = new[] { 3, 2, 4, 5, 22, FamilyArrayPlace.MaxExtendedMembers + 1, 1001, int.MaxValue, 0, 1, 2.5, -1 }.Select(count => CutterWorld.Type(0.4, count)).ToArray();

        var codes = AssertSameCut(CutterWorld.Document(new CutterOptions { Xs = [-1.2, -0.7, -0.2], Size = 0.4 }, types));

        Assert.Equal(["", "", "", "", "", .. Enumerable.Repeat("unsupported-construct", 7)], codes);
    }

    [SkippableFact]
    public void AStoredCutterArrayWithoutTheCutterFlagStillExtendsOnThePage()
    {
        var document = CutterWorld.Document(new CutterOptions { Xs = [-1.2, -0.7, -0.2], Size = 0.4 },
            CutterWorld.Type(0.4), CutterWorld.Type(0.4, count: 4));
        var indexes = new[] { 0, 1 };
        var expected = indexes.Select(index => ElementMeshes.ComputeFamilyType(document, index, smooth: true)).ToArray();
        Assert.All(expected, type => Assert.Null(type.Refusal));
        var program = ElementMeshes.BuildFamilyTypeProgram(document, indexes, Scale);
        Assert.NotNull(program.Data);
        var legacy = JsonNode.Parse(program.Data)!;
        foreach (var placement in legacy["model"]!["placements"]!.AsArray())
        {
            var array = placement!["array"]!.AsObject();
            Assert.Equal(CutterWorld.ArrayId, array["id"]!.GetValue<int>());
            Assert.True(array.Remove("cutter"));
        }

        Assert.Equal(2, Compare(expected, Run(legacy.ToJsonString()), "legacy cutter array", document.RawData.Family!.Prepared!));
    }

    [SkippableFact]
    public void ACutByAnArrayThatHoldsItsLastMemberIsComputedAsInCSharp()
    {
        var codes = AssertSameCut(CutterWorld.Document(new CutterOptions { Xs = [-1.2, -0.6, 0], Size = 0.4, LastHeld = true },
            CutterWorld.Type(0.4, 3), CutterWorld.Type(0.4, 2), CutterWorld.Type(0.4, 4)));

        Assert.Equal(["", "unsupported-construct", "unsupported-construct"], codes);
    }

    [SkippableFact]
    public void MembersThatDoNotStandAlikeAreNotExtendedOnThePageEither()
    {
        var codes = AssertSameCut(CutterWorld.Document(new CutterOptions { Xs = [-1.2, -0.6, 0], Size = 0.4, MirroredMember = 2 },
            CutterWorld.Type(0.4, 3), CutterWorld.Type(0.4, 2), CutterWorld.Type(0.4, 5)));

        Assert.Equal(["", "", "unsupported-construct"], codes);
    }

    // A cutter that a parameter shows and hides is refused for the family, before a page is given anything.
    [SkippableFact]
    public void ACutterThatAParameterHidesGivesThePageNoProgram()
    {
        var document = CutterWorld.Document(new CutterOptions { Hideable = true }, CutterWorld.Type(3));

        var program = ElementMeshes.BuildFamilyTypeProgram(document, [0], Scale);

        Assert.Null(program.Data);
        Assert.Equal(ElementMeshes.ComputeFamilyType(document, 0, smooth: true).Refusal, program.Refusal);
        Assert.Equal("unsupported-construct", program.Refusal?.Code);
    }

    // The halves of this circle of 0.1 meet above and below the path, so it reaches furthest to the side in the middle of each
    // half: three facets stop at 0.866 of the way. An arc of the path and a mitre are judged by the arcs, however they are cut.
    [SkippableTheory]
    [InlineData(3)]
    [InlineData(6)]
    public void HowFarAProfileReachesDoesNotDependOnItsFacets(int facets)
    {
        var model = SyntheticSweep.Oriented(1, new FamilyStep(0, 1), 1);
        var round = Assert.Single(model.Sweeps);
        round = SyntheticSweep.CutAs(round, facets) with { RingsByRule = false };
        // The same profile along a leg that turns a right angle after the length of a parameter.
        int far = model.Variables.Count;
        var start = round.Path[0];
        var cornered = model with
        {
            Variables = [.. model.Variables, new(SyntheticSweep.Start[0] + 0.5, false), new(SyntheticSweep.Start[2] + 1, true)],
            Equations = [.. model.Equations, new([new(far, 1), new(start.X, -1)], SyntheticSweep.Reach, 1, 0.5, 1)],
            Sweeps = [round with
            {
                Turn = null, Path = [start, start with { X = far }, start with { X = far, Z = far + 1 }], Steps = [new(0, 1), new(2, 1)],
            }],
        };

        (long, double)[] Type(double bend, double leg) =>
            [(SyntheticSweep.Bend, bend), (SyntheticSweep.SweepAngle, 1), (SyntheticSweep.Reach, leg)];
        var bent = AssertSame(Prepared(model with { Sweeps = [round] }), Type(0.101, 0), Type(0.092, 0));
        var mitred = AssertSame(Prepared(cornered), Type(0.6, 0.101), Type(0.6, 0.092));

        Assert.Equal(["", "degenerate-geometry", "", "degenerate-geometry"], [.. bent, .. mitred]);
    }

    // Data of a program written before there were sweeps has no list of them, for the family or for one loaded into it.
    [SkippableFact]
    public void DataWithoutAListOfSweepsIsComputedAsInCSharp()
    {
        var box = Model(SyntheticFamily.Leaf());
        var shape = new NestedShape
        {
            Link = new(999, 1, 5, new Dictionary<long, long>()), Model = box,
            Formulas = new FamilyFormulas(null!, null!, new Dictionary<long, FamilyFormulas.Row>
            {
                [Width] = new(Width, StorageType.Double, null, false, new(3)), [Height] = new(Height, StorageType.Double, null, false, new(2)),
            }, []),
            TypeValues = new Dictionary<long, double> { [Width] = 3, [Height] = 2 },
        };
        var placement = new FamilyPlacement(80, 61, 61, [0, 0, 0], [[1, 0, 0], [0, 1, 0], [0, 0, 1]], null);
        var stored = FamilyNested.Faces(new NestedSolution(shape, [.. box.Variables.Select(variable => variable.Stored)], [0, 0, 0]), placement)
            .ToDictionary(face => (face.ElementId, face.Key), face => face.Face);
        var host = Prepared(box);
        var prepared = host with
        {
            Model = box with { Placements = [placement] }, Elements = [.. host.Elements!, 80],
            Nested = new Dictionary<int, NestedPlacementState> { [80] = new(shape, stored) },
        };
        var records = SyntheticFamily.Leaf() with { Symbols = [new FamilySymbolRecord(61, 999, [], new Dictionary<int, FamilyLocalPlane>())] };
        var values = new Dictionary<long, double> { [Width] = 5, [Height] = 4 };
        var expected = ElementMeshes.ComputeShape(prepared, records, values, MaterialOf, 0);
        Assert.Null(expected.Refusal);
        var (data, _) =FamilyTypeProgram.Describe(prepared, records, [values], MaterialOf, IsMaterial, Scale, 0);
        var before = JsonNode.Parse(data)!;
        Assert.True(before["model"]!.AsObject().Remove("sweeps"));
        Assert.True(Assert.Single(before["shapes"]!.AsArray())!.AsObject().Remove("sweeps"));

        Assert.Equal(1, Compare([expected], Run(before.ToJsonString()), "synthetic", prepared));
        Assert.Contains(expected.Elements!, element => element.ElementId == 80 && element.Meshes.Count > 0);
    }

    // A loaded family of revolutions or sweeps, shown and given its material by parameters, is computed by the page too.
    [SkippableFact]
    public void ALoadedFamilyOfRevolutionsOrSweepsIsComputedAsInCSharp()
    {
        const int Steel = 31;
        var cylinder = FamilyNestedFormTests.Host(FamilyNestedFormTests.Cylinder(visibility: true, material: true),
            FamilyNestedFormTests.Type(1), FamilyNestedFormTests.Type(2, shows: 0), FamilyNestedFormTests.Type(2, finish: Steel),
            FamilyNestedFormTests.Type(2));
        var sweep = FamilyNestedFormTests.Host(FamilyNestedFormTests.Sweep(),
            FamilyNestedFormTests.Type(2), FamilyNestedFormTests.Type(3));

        // A plane of an instance that the loaded family places: C# gives the page where each type has it, and refuses the last.
        var aligned = FamilyNestedFormTests.AlignedHost(turned: true, numbered: true, FamilyNestedFormTests.Type(3),
            FamilyNestedFormTests.Type(5), FamilyNestedFormTests.Type(3, width: 5), FamilyNestedFormTests.Type(0));

        // The material of the symbol of an instance gives way to that of each type, to none where a type gives none.
        var ofSymbol = FamilyNestedFormTests.OfSymbol(FamilyNestedFormTests.Host(FamilyNestedFormTests.Cylinder(material: true),
            FamilyNestedFormTests.Type(1), FamilyNestedFormTests.Type(1, finish: Steel), FamilyNestedFormTests.Type(1, finish: -1)));

        foreach (var (document, types, computed) in new[] { (cylinder, 4, 4), (sweep, 2, 2), (aligned, 4, 3), (ofSymbol, 3, 3) })
        {
            var indexes = Enumerable.Range(0, types).ToList();
            var expected = indexes.Select(index => ElementMeshes.ComputeFamilyType(document, index, smooth: true)).ToList();
            var program = ElementMeshes.BuildFamilyTypeProgram(document, indexes, Scale);
            Assert.True(program.Data != null, program.Refusal?.Detail);

            Assert.Equal(computed, Compare(expected, Run(program.Data!), "synthetic", new FamilyPreparation(null, null, [], null)));
        }
    }

    // A loaded family whose solid a void of its own cuts is joined by the page as in C#, and the void shows nothing of itself.
    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALoadedCutIsComputedAsInCSharp(bool spared)
    {
        var document = FamilyNestedCombinationTests.Host(spared, FamilyNestedCombinationTests.Type(3), FamilyNestedCombinationTests.Type(5),
            FamilyNestedCombinationTests.Type(4));
        var indexes = Enumerable.Range(0, 3).ToList();
        var expected = indexes.Select(index => ElementMeshes.ComputeFamilyType(document, index, smooth: true)).ToList();
        var program = ElementMeshes.BuildFamilyTypeProgram(document, indexes, Scale);
        Assert.True(program.Data != null, program.Refusal?.Detail);

        Assert.Equal(3, Compare(expected, Run(program.Data!), "synthetic", new FamilyPreparation(null, null, [], null)));
    }

    // An imported drawing is hundreds of thousands of triangles: a page holds them compressed.
    [Fact]
    public void TheTrianglesOfAnInstanceTakenFromTheFileAreCompressed()
    {
        var model = new FamilyModel([new(0, true)], [], [])
        {
            Placements = [new(80, 61, 61, [0, 0, 0], [[1, 0, 0], [0, 1, 0], [0, 0, 1]], null)],
        };
        var faces = Enumerable.Range(0, 1000).Select(i => new GeoFace([0, 0, 0], [0, 0, 1])
        {
            OuterVertices = [[i, 0, 0], [i + 1, 0, 0], [i + 1, 1, 0], [i, 1, 0]],
        }).ToArray();
        var prepared = new FamilyPreparation(model, new Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace>(), [80], null)
        {
            Carried = new Dictionary<int, CarriedInstance>
            {
                [80] = new(faces, new Dictionary<long, double?>(), new RvtFamilyRefusal("unsupported-construct", "")),
            },
        };

        var (data, _) = FamilyTypeProgram.Describe(prepared, null, [new Dictionary<long, double>()], MaterialOf, IsMaterial, Scale, 0);

        // 2002 vertices of 24 bytes and 6000 indices of 4 are 96 thousand characters as they are.
        Assert.True(data.Length < 30_000, $"{data.Length} characters");
    }

    [SkippableFact]
    public void EveryTypeOfEverySampleIsComputedAsInCSharp()
    {
        int computed = 0;
        foreach (string file in FamilyFiles.All())
        {
            var document = RvtDocument.Open(file,
                new RvtReaderOptions { FineCircularEdges = true, SeparateFacesWithDistinctOpenings = true });
            if (document.FamilyTypes is not { Types.Count: > 0 } types) continue;
            var indexes = Enumerable.Range(0, types.Types.Count).ToList();
            var expected = indexes.Select(index => ElementMeshes.ComputeFamilyType(document, index, smooth: true)).ToList();
            var program = ElementMeshes.BuildFamilyTypeProgram(document, indexes, Scale);
            if (program.Data == null)
            {
                Assert.All(expected, type => Assert.Equal(program.Refusal, type.Refusal));
                continue;
            }
            computed += Compare(expected, Run(program.Data), Path.GetFileName(file), document.RawData.Family!.Prepared!);
            var used = expected.SelectMany(type => type.Elements ?? []).SelectMany(element => element.Meshes)
                .Select(mesh => mesh.MaterialId).Where(id => id > 0);
            Assert.Empty(used.Except(program.MaterialIds));
        }
        Assert.True(computed > 0, "No type of a sample was computed.");
    }

    private static FamilyModel Model(FamilyRecords records)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.Null(refusal);
        return model!;
    }

    // A wall from the radius 1 to the radius of the parameter, up to the height of the other, with a hollow in it.
    private static FamilyModel Tube()
    {
        // Variables: 0 the axis and the plane, 1 and 2 the radii of the wall, 3 and 4 its ends, 5 to 8 the hollow.
        FamilyVariable[] variables =
            [new(0, true), new(0.5, true), new(2, false), new(0, true), new(2, false), new(0.75, true), new(1, true), new(0.5, true), new(1.5, true)];
        IReadOnlyList<FamilyVertex> Rectangle(int inner, int outer, int bottom, int top) =>
            [new(inner, 0, bottom), new(outer, 0, bottom), new(outer, 0, top), new(inner, 0, top)];
        return new FamilyModel(variables, [new([new(2, 1)], Width, 1, 0, 70), new([new(4, 1)], Height, 1, 0, 71)], [])
        {
            Revolutions =
            [
                new(50, [Rectangle(1, 2, 3, 4), Rectangle(5, 6, 7, 8)], 2, 1, 0, 0,
                    new Dictionary<FamilyFaceKey, int>(), null, null),
            ],
        };
    }

    // A blend along Z from 0 to 1 of a circle about the origin of the radius of the parameter, in halves of 400 facets, to one
    // of the radius 1 in halves of 370.
    private static FamilyModel Cone()
    {
        // Variables: 0 the centre and the start, 1 the radius at the start, 2 its negative, 3 the end, 4 and 5 the radius at the end.
        FamilyVariable[] variables = [new(0, true), new(2, false), new(-2, false), new(1, true), new(1, true), new(-1, true)];
        IReadOnlyList<FamilyArcSegment?> Halves(int radius, int facets) =>
            [new FamilyArcSegment(0, 0, radius, 1, 0, 2, facets), new FamilyArcSegment(0, 0, radius, 1, 2, 2, facets)];
        var extrusion = new FamilyExtrusion(50, [[new(1, 0, -1), new(2, 0, -1)]], 2, 0, 3, new Dictionary<FamilyFaceKey, int>(),
            null, null, [Halves(1, 400)])
        {
            Blend = new([new(4, 0, -1), new(5, 0, -1)], Halves(4, 370), false, false),
        };
        return new FamilyModel(variables, [new([new(1, 1)], Width, 1, 0, 70), new([new(2, 1)], Width, -1, 0, 71)], [extrusion]);
    }

    /// <summary>The model with a stored face for each face it has at its stored positions, and its forms as the elements.</summary>
    internal static FamilyPreparation Prepared(FamilyModel model)
    {
        var positions = model.Variables.Select(variable => variable.Stored).ToArray();
        var faces = new Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace>();
        // The stored faces give by turns their own material, that of the symbol face, that of the graphics style and none.
        GeoFace Stored() => (faces.Count % 4) switch
        {
            0 => new([0, 0, 0], [0, 0, 1]) { RenderStyleId = 7 },
            1 => new([0, 0, 0], [0, 0, 1]) { NestedRenderStyleId = 8 },
            2 => new([0, 0, 0], [0, 0, 1]) { GeometryStyle = 5 },
            _ => new([0, 0, 0], [0, 0, 1]) { RenderStyleId = -1 },
        };
        foreach (var extrusion in model.Extrusions)
            FamilyExtrusionBuilder.Faces(extrusion, positions, key =>
            {
                if (!faces.ContainsKey((extrusion.ElementId, key))) faces[(extrusion.ElementId, key)] = Stored();
                return 0;
            });
        foreach (var revolution in model.Revolutions)
            FamilyRevolutionBuilder.Faces(revolution, positions, key =>
            {
                if (!faces.ContainsKey((revolution.ElementId, key))) faces[(revolution.ElementId, key)] = Stored();
                return 0;
            });
        // The faces of a sweep are all of one style, which the one stored face of it gives.
        foreach (var sweep in model.Sweeps) faces[(sweep.ElementId, FamilySweepBuilder.SideKey)] = Stored();
        var elements = model.Extrusions.Select(extrusion => extrusion.ElementId)
            .Concat(model.Revolutions.Select(revolution => revolution.ElementId))
            .Concat(model.Sweeps.Select(sweep => sweep.ElementId)).ToArray();
        return new FamilyPreparation(model, faces, elements, null);
    }

    // The values of a type of the sweep of an arc turned through an angle.
    private static (long Id, double Value)[] Angled(double angle) =>
        [(Width, 2), (Height, 2), (Depth, 0.2), (SyntheticSweep.Bend, 0.5), (SyntheticSweep.SweepAngle, angle)];

    /// <summary>Compares the types of a synthetic family and returns the refusal code of each, "" for a computed one.</summary>
    internal static string[] AssertSame(FamilyPreparation prepared, params (long Id, double Value)[][] types)
    {
        var values = types.Select(type => type.ToDictionary(item => item.Id, item => item.Value)).ToList();
        var expected = values.Select(type =>
            ElementMeshes.ComputeShape(prepared, null, type, MaterialOf, ElementMeshes.SmoothFacets)).ToList();
        var (data, materials) = FamilyTypeProgram.Describe(prepared, null, values, MaterialOf, IsMaterial, Scale, ElementMeshes.SmoothFacets);
        Compare(expected, Run(data), "synthetic", prepared);
        var used = expected.SelectMany(type => type.Elements ?? []).SelectMany(element => element.Meshes)
            .Select(mesh => mesh.MaterialId).Where(id => id > 0);
        Assert.Empty(used.Except(materials));
        return expected.Select(type => type.Refusal?.Code ?? "").ToArray();
    }

    private sealed record Mesh(int Material, double[] Positions, double[] Normals, int[] Indices);

    private sealed record Answer(RvtFamilyRefusal? Refusal, List<(long Id, List<Mesh> Meshes)>? Elements);

    // The page holds the meshes of an instance taken from the file in single precision.
    private static int Compare(IReadOnlyList<RvtFamilyTypeMeshes> expected, IReadOnlyList<Answer> actual, string family,
        FamilyPreparation prepared)
    {
        Assert.Equal(expected.Count, actual.Count);
        int computed = 0;
        for (int type = 0; type < expected.Count; type++)
        {
            string where = $"{family}, type {type}";
            Assert.True(expected[type].Refusal == actual[type].Refusal,
                $"{where}: C# {expected[type].Refusal?.ToString() ?? "computes"}, the script {actual[type].Refusal?.ToString() ?? "computes"}");
            if (expected[type].Elements is not { } elements) continue;
            computed++;
            Assert.Equal(elements.Select(element => (long)element.ElementId), actual[type].Elements!.Select(element => element.Id));
            for (int i = 0; i < elements.Count; i++)
            {
                var (id, meshes) = actual[type].Elements![i];
                string at = $"{where}, element {id}";
                Assert.True(elements[i].Meshes.Select(mesh => mesh.MaterialId).SequenceEqual(meshes.Select(mesh => mesh.Material)),
                    $"{at}: materials {string.Join(",", elements[i].Meshes.Select(mesh => mesh.MaterialId))} and {string.Join(",", meshes.Select(mesh => mesh.Material))}");
                foreach (var (own, other) in elements[i].Meshes.Zip(meshes))
                {
                    Assert.True(own.Indices.SequenceEqual(other.Indices), $"{at}: other triangles");
                    double tolerance = prepared.Carried?.ContainsKey((int)id) == true ? 1e-6 : Tolerance;
                    Close(own.Positions, other.Positions, Scale, tolerance, $"{at}: corner");
                    Close(own.Normals, other.Normals, 1, tolerance, $"{at}: normal");
                }
            }
        }
        return computed;

        static void Close(IReadOnlyList<double> own, IReadOnlyList<double> other, double scale, double tolerance, string what)
        {
            Assert.True(own.Count == other.Count, $"{what}s: {own.Count} and {other.Count} numbers");
            for (int i = 0; i < own.Count; i++)
                Assert.True(Math.Abs(own[i] * scale - other[i]) <= tolerance * Math.Max(1, Math.Abs(other[i])),
                    $"{what} number {i}: {own[i] * scale} and {other[i]}");
        }
    }

    // Writes what each type gives as bytes: the numbers of a large family do not fit a text.
    private const string Harness = """
        'use strict';
        const fs = require('fs');
        const [script, data, output] = process.argv.slice(2);
        require(script);
        const out = fs.openSync(output, 'w');
        const bytes = array => fs.writeSync(out, new Uint8Array(array.buffer, array.byteOffset, array.byteLength));
        const int = value => bytes(Int32Array.of(value));
        const text = value => { const encoded = Buffer.from(value, 'utf8'); int(encoded.length); bytes(encoded); };
        (async () => {
          const program = await globalThis.familyTypeProgram(fs.readFileSync(data, 'utf8'));
          int(program.count);
          for (let type = 0; type < program.count; type++) {
            const answer = program.compute(type);
            if (answer.refusal) { int(1); text(answer.refusal.code); text(answer.refusal.detail); continue; }
            int(0);
            int(answer.elements.length);
            for (const element of answer.elements) {
              text(String(element.id));
              int(element.meshes.length);
              for (const mesh of element.meshes) {
                int(mesh.material); int(mesh.positions.length); int(mesh.indices.length);
                bytes(mesh.positions); bytes(mesh.normals); bytes(mesh.indices);
              }
            }
          }
          fs.closeSync(out);
        })();
        """;

    /// <summary>The script takes a hole that runs along the outline as C# does. No family gives such a face alone, so the
    /// function is asked by itself.</summary>
    [SkippableFact]
    public void Script_LeavesAHoleAlongTheOutlineOpen()
    {
        (double X, double Y)[] outline = [(0, 0), (10, 0), (10, 10), (0, 10)];
        foreach (var (left, bottom) in new[] { (4, 0), (8, 4), (4, 8), (0, 4), (4, 1) })
        {
            (double X, double Y)[] points =
                [.. outline, (left, bottom), (left, bottom + 2), (left + 2, bottom + 2), (left + 2, bottom)];
            int[][] loops = [[0, 1, 2, 3], [4, 5, 6, 7]];
            int[] expected = [.. GeTess.TriangulateFace(points, loops).SelectMany(t => new[] { t.A, t.B, t.C })];
            Assert.Equal(96, expected.Chunk(3).Sum(t => Math.Abs(GeTess.SignedArea(t.Select(i => points[i]).ToArray()))), 9);

            string coordinates = string.Join(",", points.Select(p => FormattableString.Invariant($"[{p.X},{p.Y}]")));
            var answer = RunFaceScript($"console.log(JSON.stringify(triangulateFace([{coordinates}],[[0,1,2,3],[4,5,6,7]])));");
            Assert.Equal(expected, answer.AsArray().Select(value => value!.GetValue<int>()));
        }
    }

    [SkippableFact]
    public void Script_LeavesATiltedNotchOpenForEveryOutlineStart()
    {
        var results = RunFaceScript("""
            const p = (x,y) => [7*x+3*y, 11*x+4*y, 13*x+5*y];
            const outline = [p(0,0),p(10,0),p(10,10),p(0,10)];
            const hole = [p(4,0),p(4,2),p(6,2),p(6,0)];
            const results = outline.map((_, start) => {
              const outer = [...outline.slice(start), ...outline.slice(0,start)];
              const target = {positions: [], normals: [], indices: []};
              const ok = appendFace({outer, inner: [hole], normal: [3,4,-5]}, target);
              let area = 0;
              for (let i = 0; i < target.indices.length; i += 3) {
                const [a,b,c] = target.indices.slice(i,i+3).map(j => target.positions.slice(3*j,3*j+3));
                // The XY area is five times the area before tilting (the determinant of p's XY map).
                area += Math.abs((b[0]-a[0])*(c[1]-a[1])-(b[1]-a[1])*(c[0]-a[0])) / 10;
              }
              return {ok, area};
            });
            console.log(JSON.stringify(results));
            """).AsArray();
        Assert.Equal(4, results.Count);
        for (int i = 0; i < results.Count; i++)
        {
            var result = results[i]!;
            Assert.True(result["ok"]!.GetValue<bool>() && result["area"]!.GetValue<double>() == 96, $"start {i}: {result}");
        }
    }

    [SkippableFact]
    public void Script_RejectsAThinRingCrossingTheOutline()
    {
        var answer = RunFaceScript("""
            const outer = [[0,0,0],[10,0,0],[10,10,0],[0,10,0]];
            const hole = [[9,4,0],[9,4.00001,0],[11,4.00001,0],[11,4,0]];
            const target = {positions: [], normals: [], indices: []};
            const ok = appendFace({outer, inner: [hole], normal: [0,0,1]}, target);
            console.log(JSON.stringify({ok, maxX: Math.max(...target.positions.filter((_, i) => i % 3 === 0))}));
            """);
        Assert.Equal(10, answer["maxX"]!.GetValue<double>());
        Assert.False(answer["ok"]!.GetValue<bool>());
    }

    [SkippableTheory]
    [InlineData(100000, 0)]
    [InlineData(10000, 0)]
    [InlineData(100000, -0.000001)]
    public void Script_DistinguishesWideTiltedNotchFromCrossing(double width, double bottom)
    {
        var answer = RunFaceScript(FormattableString.Invariant($$"""
            const p = (x,y) => [7*x+3*y, 11*x+4*y, 13*x+5*y];
            const width = {{width}}, bottom = {{bottom}};
            const outer = [p(0,10),p(0,0),p(width,0),p(width,10)];
            const hole = [p(.49*width,bottom),p(.49*width,2),p(.51*width,2),p(.51*width,bottom)];
            const target = {positions: [], normals: [], indices: []};
            const ok = appendFace({outer, inner: [hole], normal: [3,4,-5]}, target);
            let area = 0;
            for (let i = 0; i < target.indices.length; i += 3) {
              const [a,b,c] = target.indices.slice(i,i+3).map(j => target.positions.slice(3*j,3*j+3));
              area += Math.abs((b[0]-a[0])*(c[1]-a[1])-(b[1]-a[1])*(c[0]-a[0])) / 10;
            }
            console.log(JSON.stringify({ok, area}));
            """));
        Assert.True(answer["ok"]!.GetValue<bool>() == (bottom == 0), $"{answer}");
        Assert.Equal((bottom == 0 ? 9.96 : 10) * width, answer["area"]!.GetValue<double>(), 4);
    }

    [SkippableTheory]
    [InlineData(1e9, 10, -3e-7, 2, false, 1e10)]
    [InlineData(1e9, 10, 0, 2, true, 9.6e9)]
    [InlineData(1e3, 10, -3e-7, 2, false, 1e4)]
    [InlineData(1e9, 1e-5, 3e-7, 9.7e-6, true, 8120)]
    public void Script_PreservesPerpendicularTrimSeparation(double width, double height, double bottom,
        double top, bool expectedOk, double expectedArea)
    {
        var answer = RunFaceScript(FormattableString.Invariant($$"""
            const width = {{width}}, height = {{height}}, bottom = {{bottom}}, top = {{top}};
            const outer = [[0,0,0],[width,0,0],[width,height,0],[0,height,0]];
            const left = .4 * width, right = .6 * width;
            const hole = [[left,bottom,0],[left,top,0],[right,top,0],[right,bottom,0]];
            const target = {positions: [], normals: [], indices: []};
            const ok = appendFace({outer, inner: [hole], normal: [0,0,1]}, target);
            let area = 0, outside = false;
            for (let i = 0; i < target.indices.length; i += 3) {
              const [a,b,c] = target.indices.slice(i,i+3).map(j => target.positions.slice(3*j,3*j+3));
              area += Math.abs((b[0]-a[0])*(c[1]-a[1])-(b[1]-a[1])*(c[0]-a[0])) / 2;
              outside ||= [a,b,c].some(p => p[1] < 0 || p[1] > height);
            }
            console.log(JSON.stringify({ok, area, outside}));
            """));
        Assert.True(answer["ok"]!.GetValue<bool>() == expectedOk, $"{answer}");
        Assert.InRange(answer["area"]!.GetValue<double>(), expectedArea - 1e-4, expectedArea + 1e-4);
        Assert.False(answer["outside"]!.GetValue<bool>());
    }

    [SkippableTheory]
    [InlineData(true, false, false, 64)]
    [InlineData(true, true, false, 64)]
    [InlineData(false, false, false, 68)]
    [InlineData(true, false, true, 62)]
    public void Script_PreservesBothRegionsOfANotchedFace(bool through, bool stripFirst, bool interiorHoles, double expected)
    {
        var answer = RunFaceScript($$"""
            const outer = [[0,0,0],[10,0,0],[10,10,0],[0,10,0]];
            const rect = (l,b,r,t) => [[l,b,0],[l,t,0],[r,t,0],[r,b,0]];
            const notch = rect(6,4,10,8), strip = rect(2,{{(through ? 0 : 1)}},4,{{(through ? 10 : 9)}});
            const inner = {{(stripFirst ? "[strip, notch]" : "[notch, strip]")}};
            if ({{(interiorHoles ? "true" : "false")}}) inner.unshift(rect(.5,2,1.5,3),rect(7,1,8,2));
            const target = {positions: [], normals: [], indices: []};
            const ok = appendFace({outer, inner, normal: [0,0,1]}, target);
            let area = 0, crossesStrip = false;
            for (let i = 0; i < target.indices.length; i += 3) {
              const [a,b,c] = target.indices.slice(i,i+3).map(j => target.positions.slice(3*j,3*j+3));
              area += Math.abs((b[0]-a[0])*(c[1]-a[1])-(b[1]-a[1])*(c[0]-a[0])) / 2;
              if (Math.max(a[0], b[0], c[0]) > 2 && Math.min(a[0], b[0], c[0]) < 4) crossesStrip = true;
            }
            console.log(JSON.stringify({ok, area, crossesStrip}));
            """);
        Assert.True(answer["ok"]!.GetValue<bool>(), $"{answer}");
        Assert.Equal(expected, answer["area"]!.GetValue<double>(), 9);
        if (through) Assert.False(answer["crossesStrip"]!.GetValue<bool>());
    }

    [SkippableFact]
    public void Script_RejectsAnEdgeCrossingAConcavityWithInteriorVertices()
    {
        var answer = RunFaceScript("""
            const outer = [[0,0,0],[10,0,0],[10,10,0],[3,10,0],[3,4,0],[2,4,0],[2,10,0],[0,10,0]];
            const hole = [[1,5,0],[1,6,0],[8,6,0],[8,5,0]];
            const target = {positions: [], normals: [], indices: []};
            console.log(JSON.stringify(appendFace({outer, inner: [hole], normal: [0,0,1]}, target)));
            """);
        Assert.False(answer.GetValue<bool>());
    }

    [SkippableFact]
    public void Script_CutsAnArcAlongTheAnglesOfTheEngineBitForBit()
    {
        // The library functions of .NET and of the page differ in the last bit for about one angle in forty. A cap cut along
        // them then triangulates two ways where its points tie, so both sides use the same arithmetic.
        double[] angles = [.. Enumerable.Range(0, 3000).Select(k => (k - 1500) * 0.0043 + Math.Sin(k) * 0.37)];
        (double Y, double X)[] vectors = [.. Enumerable.Range(0, 3000).Select(k => (Math.Sin(k * 1.3) * (1 + k % 7), Math.Cos(k * 0.7) * (1 + k % 5)))];
        string Numbers(IEnumerable<double> values) => string.Join(",", values.Select(v => v.ToString("R", System.Globalization.CultureInfo.InvariantCulture)));
        var answer = RunFaceScript($$"""
            const angles = [{{Numbers(angles)}}], ys = [{{Numbers(vectors.Select(v => v.Y))}}], xs = [{{Numbers(vectors.Select(v => v.X))}}];
            console.log(JSON.stringify({cos: angles.map((a) => cosSin(a)[0]), sin: angles.map((a) => cosSin(a)[1]),
              atan: ys.map((y, i) => atan2(y, xs[i]))}));
            """);
        for (int i = 0; i < angles.Length; i++)
        {
            var (cos, sin) = FamilyContourChecks.CosSin(angles[i]);
            Assert.Equal(BitConverter.DoubleToInt64Bits(cos), BitConverter.DoubleToInt64Bits(answer["cos"]![i]!.GetValue<double>()));
            Assert.Equal(BitConverter.DoubleToInt64Bits(sin), BitConverter.DoubleToInt64Bits(answer["sin"]![i]!.GetValue<double>()));
            Assert.InRange(cos - Math.Cos(angles[i]), -1e-14, 1e-14);
            Assert.InRange(sin - Math.Sin(angles[i]), -1e-14, 1e-14);
            double angle = FamilyContourChecks.Atan2(vectors[i].Y, vectors[i].X);
            Assert.Equal(BitConverter.DoubleToInt64Bits(angle), BitConverter.DoubleToInt64Bits(answer["atan"]![i]!.GetValue<double>()));
            Assert.InRange(angle - Math.Atan2(vectors[i].Y, vectors[i].X), -1e-14, 1e-14);
        }
    }

    private static JsonNode RunFaceScript(string probe)
    {
        const string after = "  // ---- A type of the family (ElementMeshes.ComputeShape).";
        string script = RvtFamilyTypeProgram.Script;
        Assert.Contains(after, script);
        string folder = Directory.CreateTempSubdirectory("rvtio-family-face-").FullName;
        try
        {
            string path = Path.Combine(folder, "face.js");
            File.WriteAllText(path, script.Replace(after, "  {\n" + probe + "\n  }\n" + after));
            var start = new ProcessStartInfo("node") { RedirectStandardOutput = true, UseShellExecute = false };
            start.ArgumentList.Add(path);
            using var process = StartNode(start);
            string answer = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            Assert.Equal(0, process.ExitCode);
            return JsonNode.Parse(answer)!;
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    private static Process StartNode(ProcessStartInfo start)
    {
        const int fileNotFound = 2; // ERROR_FILE_NOT_FOUND on Windows, ENOENT on Unix
        try { return Process.Start(start) ?? throw new InvalidOperationException("Node.js did not start a process."); }
        catch (Win32Exception error) when (error.NativeErrorCode == fileNotFound && !NodeExists())
        {
            throw new SkipException("Node.js is not on the PATH.");
        }

        static bool NodeExists()
        {
            // On Unix, a present executable with a missing interpreter can also report ENOENT.
            string name = OperatingSystem.IsWindows() ? "node.exe" : "node";
            return File.Exists(name) || File.Exists(Path.Combine(AppContext.BaseDirectory, name))
                || (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                    .Any(directory => File.Exists(Path.Combine(directory.Trim('"'), name)));
        }
    }

    private static List<Answer> Run(string data)
    {
        string folder = Directory.CreateTempSubdirectory("rvtio-family-program-").FullName;
        try
        {
            string script = Path.Combine(folder, "family_types.js"), harness = Path.Combine(folder, "harness.js"),
                input = Path.Combine(folder, "data.json"), output = Path.Combine(folder, "answers.bin");
            File.WriteAllText(script, RvtFamilyTypeProgram.Script);
            File.WriteAllText(harness, Harness);
            File.WriteAllText(input, data);
            var start = new ProcessStartInfo("node") { RedirectStandardError = true, UseShellExecute = false };
            foreach (string argument in new[] { harness, script, input, output }) start.ArgumentList.Add(argument);
            using (var process = StartNode(start))
            {
                string error = process.StandardError.ReadToEnd();
                process.WaitForExit();
                Assert.True(process.ExitCode == 0, error);
            }
            using var reader = new BinaryReader(File.OpenRead(output), Encoding.UTF8);
            string Text() => Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadInt32()));
            double[] Doubles(int count) => [.. Enumerable.Range(0, count).Select(_ => reader.ReadDouble())];
            return [.. Enumerable.Range(0, reader.ReadInt32()).Select(_ =>
            {
                if (reader.ReadInt32() != 0) return new Answer(new(Text(), Text()), null);
                var elements = new List<(long, List<Mesh>)>();
                for (int count = reader.ReadInt32(); count > 0; count--)
                {
                    long id = long.Parse(Text(), System.Globalization.CultureInfo.InvariantCulture);
                    var meshes = new List<Mesh>();
                    for (int mesh = reader.ReadInt32(); mesh > 0; mesh--)
                    {
                        int material = reader.ReadInt32(), numbers = reader.ReadInt32(), indices = reader.ReadInt32();
                        meshes.Add(new(material, Doubles(numbers), Doubles(numbers),
                            [.. Enumerable.Range(0, indices).Select(_ => reader.ReadInt32())]));
                    }
                    elements.Add((id, meshes));
                }
                return new Answer(null, elements);
            })];
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
