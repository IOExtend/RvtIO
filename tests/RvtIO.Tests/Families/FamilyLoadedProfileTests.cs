using System.Text.Json.Nodes;
using RvtIO.Families;
using RvtIO.Model;
using Xunit;
using static RvtIO.Tests.Families.SyntheticLoadedProfile;
using static RvtIO.Tests.Families.SyntheticSweep;

namespace RvtIO.Tests.Families;

public class FamilyLoadedProfileTests
{
    // The profile of Pi() drawn by a profile family: the same solid in every type. The drawing was saved with other lengths than
    // the host gives it, which move nothing.
    [Theory]
    [InlineData(2, 2, 0.2)]
    [InlineData(3, 4, 0.3)]
    public void AProfileOfALoadedFamilyIsSweptAsTheSameProfileSketchedInPlace(double width, double height, double depth)
    {
        var sketched = Faces(Pi(), (Width, width), (Height, height), (Depth, depth));

        var loaded = Faces(Swept(Rectangle()), (Width, width), (Height, height), (Depth, depth));

        AssertSameFaces(sketched, loaded);
    }

    [Fact]
    public void TheStoredPositionsAreThoseOfTheValuesTheHostGivesTheProfile()
    {
        var stored = new Dictionary<int, IReadOnlyList<GeoFace>> { [Sweep] = Faces(Pi(), (Width, 2), (Height, 2), (Depth, 0.2)) };
        var saved = new Dictionary<long, double> { [Width] = 2, [Height] = 2, [Depth] = 0.2 };

        var refusal = FamilySavedState.Check(Built(Swept(Rectangle())), saved, (_, _) => 0, stored);

        Assert.Null(refusal);
    }

    // An unlocked dimension of the family that the lengths of the host override holds in no type, the saved one included.
    [Fact]
    public void ADimensionOfTheFamilyThatTheHostOverridesIsNotCarried()
    {
        var rectangle = Rectangle();
        var width = SyntheticFamily.Linear(38, 0, 8, [(44, 0, -1), (42, 0, -1)], [0], [-1], [0.25]);
        // Its sides are kept along their axis: an end that nothing keeps is one Revit may turn to meet such a dimension.
        var kept = rectangle.Records.Lines.Where(line => line.Id is 42 or 44)
            .Select(line => new FamilySketchConstraint(line.SketchId, "VarSketchHorVerConstrObj", line.Id));
        var profile = rectangle with
        {
            Records = rectangle.Records with
            {
                Dimensions = [.. rectangle.Records.Dimensions, width], Constraints = [.. rectangle.Records.Constraints, .. kept],
            },
        };
        var stored = new Dictionary<int, IReadOnlyList<GeoFace>> { [Sweep] = Faces(Pi(), (Width, 2), (Height, 2), (Depth, 0.2)) };

        var refusal = FamilySavedState.Check(Built(Swept(profile)),
            new Dictionary<long, double> { [Width] = 2, [Height] = 2, [Depth] = 0.2 }, (_, _) => 0, stored);

        Assert.Null(refusal);
    }

    // The profile is mirrored across its y, or turned counterclockwise from the x of its plane to the y; the plane here has its x
    // to the side of the path (world x) and its y along the normal of the path (world y). The corner rounded makes the way it is
    // laid visible.
    [Theory]
    [InlineData(false, 0, 1, 0, 0, 1)]
    [InlineData(true, 0, -1, 0, 0, 1)]
    [InlineData(false, 1, 0, -1, 1, 0)]
    [InlineData(false, 2, -1, 0, 0, -1)]
    [InlineData(false, 3, 0, 1, -1, 0)]
    public void AMirroredOrTurnedProfileIsLaidSo(bool flipped, int quarters, int xx, int xy, int yx, int yy)
    {
        var records = Swept(RoundedRectangle(), flipped: flipped, angle: quarters * Math.PI / 2);

        var faces = Faces(records, (Width, 2), (Height, 2), (Depth, 0.2));

        double x = 0.1, y = 0.15, r = 0.1, c = r * Math.Cos(Math.PI / 6);
        (double U, double V)[] drawn =
            [(-0.1, 0), (0.2, 0), (0.2, y), (x + c, y + r / 2), (x + r / 2, y + c), (x, 0.25), (-0.1, 0.25)];
        // The cap where the path starts: both its ends are at height 0, the other one to the right.
        AssertCorners(Assert.Single(faces, face => face.Normal[2] < -0.5 && face.OuterVertices!.All(p => Math.Abs(p[2]) < 1e-9 && p[0] < 0)), 0, 1,
            [.. drawn.Select(p => (-1 + xx * p.U + xy * p.V, yx * p.U + yy * p.V))]);
    }

    [Fact]
    public void ACircleOfALoadedFamilyIsSweptAsTheSameCircleSketchedInPlace()
    {
        var sketched = Faces(Round(), (Width, 3), (Height, 4), (Depth, 0.3));

        var loaded = Faces(Swept(Circle()), (Width, 3), (Height, 4), (Depth, 0.3));

        AssertSameFaces(sketched, loaded);
    }

    // With the points the file stores kept, a circle is cut finer than three chords to the quarter, and no face tag names a curve
    // of a loaded profile: the faces along the path say how it is cut.
    [Fact]
    public void TheArcsOfALoadedProfileAreCutAsItsStoredFacesCutThem()
    {
        var model = Built(Swept(Circle()));
        var sweep = Assert.Single(model.Sweeps);
        var positions = model.Variables.Select(variable => variable.Stored).ToArray();
        double radius = positions[sweep.Arcs![0][0]!.Value.Radius];
        var fine = sweep with
        {
            Arcs = [.. sweep.Arcs.Select(loop => (IReadOnlyList<FamilyArcSegment?>)[.. loop.Select(arc => (FamilyArcSegment?)(arc!.Value with { Facets = 14 }))])],
        };
        List<GeoFace> Stored(FamilySweep cut)
        {
            var faces = FamilySweepBuilder.Faces(cut, positions);
            foreach (var face in faces)
            {
                face.RenderStyleId = 7;
                if (face.OuterVertices!.Count == 4) face.Surface = LegOfPi(face, radius);
            }
            return faces;
        }
        var stored = Stored(fine);
        string? Refused(IReadOnlyList<GeoFace> faces, out FamilyModel? cut)
        {
            (cut, _, var refusal) = FamilySavedState.Reproduce(model,
                new Dictionary<long, double> { [Width] = 2, [Height] = 2, [Depth] = 0.2 }, (_, _) => 0,
                new Dictionary<int, IReadOnlyList<GeoFace>> { [Sweep] = faces });
            return refusal?.Detail;
        }

        Assert.Null(Refused(stored, out var read));
        Assert.All(Assert.Single(read!.Sweeps).Arcs![0], arc => Assert.Equal(14, arc!.Value.Facets));
        // The same with the end faces stored looking into the solid.
        Assert.Null(Refused(Stored(fine with { CapsTurned = FamilyEnds.Both }), out _));
        // Rows along the path that are not cut alike do not say how the ends are cut: here one row lacks a facet inside it.
        var inside = stored.Where(face => face.Surface != null).ElementAt(1);
        Assert.NotNull(Refused([.. stored.Where(face => face != inside)], out _));
    }

    // The cylinder about the segment of the path of Pi() that the facet of a circle on it is on.
    private static RvtIO.Internal.ExactSurface LegOfPi(GeoFace face, double radius)
    {
        (double[] Origin, double[] X, double[] Y, double[] Z)[] legs =
        [
            ([-1, 0, 0], [1, 0, 0], [0, 1, 0], [0, 0, 1]), ([0, 0, 2], [0, 1, 0], [0, 0, 1], [1, 0, 0]),
            ([1, 0, 0], [1, 0, 0], [0, 1, 0], [0, 0, 1]),
        ];
        var leg = legs.Single(leg => face.OuterVertices!.All(corner =>
        {
            var from = corner.Zip(leg.Origin, (at, origin) => at - origin).ToArray();
            double along = from.Zip(leg.Z, (a, b) => a * b).Sum();
            return Math.Abs(Math.Sqrt(from.Sum(a => a * a) - along * along) - radius) < 1e-9;
        }));
        return RvtIO.Internal.ExactSurface.Cylinder(leg.Origin, leg.X, leg.Y, leg.Z, radius)!;
    }

    // Along one arc the profile may stand anywhere on it, and along an arc only the arcs of a profile are carried.
    [Fact]
    public void AProfileOfALoadedFamilyIsCarriedRoundAnArcFromWhereverOnItItStands()
    {
        var turned = Turned();
        var sweep = turned.Sweeps![0];
        var held = turned with
        {
            Lines = [.. turned.Lines.Where(line => line.SketchId != 70)],
            Joints = [.. turned.Joints.Where(joint => joint.LineId > 0)],
            Constraints = [.. turned.Constraints.Where(constraint => constraint.SketchId != 70)],
            Dimensions = [.. turned.Dimensions.Where(dimension => dimension.Id is not (84 or 86))],
            RadialDimensions = [.. turned.RadialDimensions!.Where(radial => radial.Id != 91)],
            Referrers = [.. turned.Referrers.Where(referrer => referrer.RecordId is not (81 or 82 or 90 or 91) && referrer.TargetId != 70)],
            Sweeps = [sweep with
            {
                ProfileSketchId = 0, Loops = [], ProfilePlanes = [sweep.ProfilePlanes[0]], SideFaces = new Dictionary<int, FamilySideFace>(),
                Loaded = Circle() with { Origin = sweep.ProfileOrigin },
            }],
        };
        (long, double)[] values = [(Width, 2), (Height, 2), (Depth, 0.2), (Bend, 0.5), (SweepAngle, 1.0)];
        var expected = Faces(held, values);

        AssertSameFaces(expected, Faces(Slid(held, Math.PI * 3 / 4), values));
        // The profile has no sketch here (0), which lines of no sketch have too: the move leaves those where they are.
        var loose = new FamilySketchLine(99, 0, true, [1, 2, 3], [4, 5, 6]);
        var slid = Slid(held, Math.PI * 3 / 4);
        var moved = FamilyProfileSlide.Apply(slid with { Lines = [.. slid.Lines, loose] }, out _);
        Assert.NotEqual(slid.Sweeps![0].ProfileOrigin, moved.Sweeps![0].ProfileOrigin);
        Assert.Same(loose, moved.Lines[^1]);
        // The lines of a rectangle are carried round the arc too: rings in planes and cylinders.
        Assert.True(SyntheticSweep.Volume(SyntheticSweep.Faces(
            held with { Sweeps = [held.Sweeps![0] with { Loaded = Rectangle() with { Origin = sweep.ProfileOrigin } }] }, 48, values)) > 0);
    }

    // A group of the profile that nothing of a checked kind holds stays where the host's saved type has it: a host type that
    // moves it is refused, naming the sweep.
    [Fact]
    public void AGroupOfAProfileThatNothingHoldsStaysWhereTheHostHasIt()
    {
        var rectangle = Rectangle();
        var loose = Swept(rectangle with
        {
            Records = rectangle.Records with
            {
                Planes = [.. rectangle.Records.Planes.Select(plane => plane.ElementId == 1 ? plane with { ReferenceName = 12 } : plane)],
            },
            Values = new Dictionary<long, double> { [Inside] = 0.15, [Thickness] = 0.25 },
        });

        Assert.Null(Compute(loose, (Width, 2), (Height, 2), (Depth, 0.15)).Refusal);
        var moved = Compute(loose, (Width, 2), (Height, 2), (Depth, 0.3)).Refusal;
        Assert.Equal(("unverified-anchor", "50"), (moved?.Code, moved?.Detail));
    }

    // The profile is solved at the numbers the host gives it, which the verified holds of a family do not cover: a group of it
    // that they move from where its drawing stores it is refused, whatever plane is the oldest element that holds it.
    [Fact]
    public void AGroupOfAProfileThatTheNumbersOfTheHostMoveIsRefusedAsBefore()
    {
        var rectangle = Rectangle();
        var loose = Swept(rectangle with
        {
            Records = rectangle.Records with
            {
                Planes = [.. rectangle.Records.Planes.Select(plane => plane.ElementId == 1 ? plane with { ReferenceName = 12 } : plane)],
            },
            Values = new Dictionary<long, double> { [Inside] = 0.3, [Thickness] = 0.25 },
        });

        AssertRefused(loose, "unsupported-construct", "unverified-anchor");
    }

    // A length of the profile the host does not drive keeps the value the host holds for it, whatever a formula of the profile
    // gives it, as long as the host drives nothing the formula could follow.
    [Fact]
    public void ALengthTheHostDoesNotDriveStaysAsTheHostHoldsIt()
    {
        var profile = Rectangle() with { Parameters = new Dictionary<long, long>() };
        profile = profile with { Records = profile.Records with { FormulaParameterIds = new HashSet<long> { Thickness } } };

        var faces = Faces(Swept(profile), (Width, 3), (Height, 4), (Depth, 0.7));

        AssertSameFaces(Faces(Pi(), (Width, 3), (Height, 4), (Depth, 0.2)), faces);
    }

    // A round profile gives its radius by a formula of its diameter, and the host drives the radius: the value of the host is
    // what is drawn, the formula being worked backwards for the diameter.
    [Theory]
    [InlineData(Inside)]
    [InlineData(Thickness)] // a length the circle does not use
    public void ALengthTheHostDrivesIsDrawnWhateverFormulaTheProfileHasForIt(long formula)
    {
        var circle = Circle();
        var with = circle with { Records = circle.Records with { FormulaParameterIds = new HashSet<long> { formula } } };

        AssertSameFaces(Faces(Swept(circle), (Width, 3), (Height, 4), (Depth, 0.3)), Faces(Swept(with), (Width, 3), (Height, 4), (Depth, 0.3)));
    }

    // A line of a profile family is the shape itself: what a parameter that hides it does to the sweep is not known.
    [Fact]
    public void AParameterThatShowsALineOfALoadedProfileIsNotComputed()
    {
        var profile = Rectangle();
        profile = profile with
        {
            Records = profile.Records with { Associations = [new(41, (long)BuiltIns.BuiltInParameter.IS_VISIBLE_PARAM, 201)] },
        };

        AssertRefused(Swept(profile), "unsupported-construct", "association -1006205 of element 41");
    }

    // The offsets, the turn and the mirror of the profile of a sweep, drawn in place or by a profile family, are read as the
    // file stores them for the saved type. Parameters that give them hold them so in every type that gives those parameters
    // what the saved type does, where the sweep is what it is without them; any other type is refused.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ParametersThatPlaceTheProfileOfASweepHoldItAsSaved(bool loaded)
    {
        var records = loaded ? Swept(Rectangle()) : Pi();
        var placed = records with
        {
            Associations = [.. records.Associations, new(Sweep, (long)BuiltIns.BuiltInParameter.PROFILE_OFFSET_X, 301),
                new(Sweep, (long)BuiltIns.BuiltInParameter.PROFILE_OFFSET_Y, 302),
                new(Sweep, (long)BuiltIns.BuiltInParameter.PROFILE_ANGLE, 303),
                new(Sweep, (long)BuiltIns.BuiltInParameter.PROFILE_FLIPPED_HOR, 304)],
        };

        var model = Built(placed);

        // The offsets of the profile of a loaded family are laid as the parameters that give them: a type that gives them none is refused.
        (long, double)[] offsets = loaded ? [(301, 0), (302, 0)] : [];
        AssertSameFaces(Faces(records, (Width, 3), (Height, 4), (Depth, 0.3)), Faces(placed, [(Width, 3), (Height, 4), (Depth, 0.3), .. offsets]));
        var held = Assert.Single(model.HeldPlanes);
        Assert.Equal(Sweep, held.ElementId);
        Assert.Equal(loaded ? [303L, 304L] : [301L, 302L, 303L, 304L], held.Inputs);
        Assert.Equal("profile of sweep 50", held.Detail);
        // Of a loaded profile family the offsets move the profile by themselves, so the angle is what a type may not move.
        Dictionary<long, double> Given(double moved) => new() { [301] = loaded ? 0 : moved, [302] = 0, [303] = loaded ? moved : 0, [304] = 0, [Width] = 3 };
        var prepared = new FamilyPreparation(model, null, [], null) { SavedValues = Given(0) };
        Assert.Null(prepared.MovedPlane(Given(0)));
        Assert.Equal("unsupported-construct profile of sweep 50", prepared.MovedPlane(Given(0.1)) is { } moved
            ? $"{moved.Code} {moved.Detail}" : "");
    }

    // An offset is signed: a parameter that moves a profile one way in one type moves it the other way in another, and no length
    // is below zero for it.
    [Fact]
    public void AParameterThatOffsetsAProfileMayBeBelowZero()
    {
        var records = Swept(Rectangle());
        var placed = records with { Associations = [.. records.Associations, new(Sweep, (long)BuiltIns.BuiltInParameter.PROFILE_OFFSET_X, 301)] };
        double[] Lowest(List<GeoFace> faces) => [.. Enumerable.Range(0, 3).Select(axis => faces.SelectMany(face => face.OuterVertices!).Min(p => p[axis]))];

        var back = Lowest(Faces(placed, (Width, 3), (Height, 4), (Depth, 0.3), (301, -0.1), (302, 0)));
        var forward = Lowest(Faces(placed, (Width, 3), (Height, 4), (Depth, 0.3), (301, 0.1), (302, 0)));

        Assert.Equal(0.2, back.Zip(forward).Sum(pair => Math.Abs(pair.First - pair.Second)), 9);
    }

    // No file shows which way a parameter moves a mirrored profile, so a mirrored profile that a parameter offsets is refused.
    [Fact]
    public void AMirroredProfileThatAParameterOffsetsIsRefused()
    {
        var records = Swept(Rectangle(), flipped: true);
        var placed = records with
        {
            Associations = [.. records.Associations, new(Sweep, (long)BuiltIns.BuiltInParameter.PROFILE_OFFSET_X, 301)],
        };

        Assert.NotEmpty(Faces(records, (Width, 3), (Height, 4), (Depth, 0.3)));
        AssertRefused(placed, "unsupported-construct", "offset of the mirrored profile of 50");
    }

    // What else of a sweep a parameter gives, such as the type of the profile family it draws, is not read.
    [Fact]
    public void AnyOtherParameterOfASweepIsRefused() =>
        AssertRefused(Swept(Rectangle()) with { Associations = [new(Sweep, (long)BuiltIns.BuiltInParameter.PROFILE_FAM_TYPE, 305)] },
            "unrecognized-reference", "association -1001816 of element 50");

    // A plane of an instance in the profile family that misses its origin stays where the family's saved type has it, which
    // the host does not say it gives that instance. A parameter reaches the instance and the side it is aligned to moves, so
    // the alignment is not one that only places it.
    [Fact]
    public void AProfileThatHoldsAPlaneOfAnInstanceOfItsOwnIsRefused()
    {
        var profile = Rectangle();
        profile = profile with
        {
            Records = profile.Records with
            {
                Instances = [new FamilyInstanceRecord(60, 61, 61, [-0.35, 0, 0], [[1, 0, 0], [0, 1, 0], [0, 0, 1]], -1)],
                Symbols = [new FamilySymbolRecord(61, 999, [], new Dictionary<int, FamilyLocalPlane> { [2] = new([0.5, 0, 0], [1, 0, 0]) })],
                Dimensions = [.. profile.Records.Dimensions, SyntheticFamily.Alignment(62, 0, (42, 0, -1), (60, 2, -1))],
                Associations = [.. profile.Records.Associations, new(60, 555, 203)],
            },
        };

        AssertRefused(Swept(profile), "unsupported-construct", "plane 2 of instance 60 measured by 62");
    }

    // A formula that the host could change is not calculated: the profile is what the saved type gives, in every type that gives
    // the parameters the host drives what the saved one does, and any other type is refused.
    [Theory]
    [InlineData(Inside)]     // the host drives what a formula of the profile gives
    [InlineData(Thickness)] // a formula that may follow what the host drives
    public void AFormulaOfTheProfileThatTheHostCouldChangeHoldsTheProfileAsSaved(long formula)
    {
        var plain = Swept(Rectangle());
        var records = Swept(Rectangle() with
        {
            Records = Rectangle().Records with { FormulaParameterIds = new HashSet<long> { formula } },
        });

        var model = Built(records);

        AssertSameFaces(Faces(plain, (Width, 3), (Height, 4), (Depth, 0.2)), Faces(records, (Width, 3), (Height, 4), (Depth, 0.2)));
        var held = Assert.Single(model.HeldPlanes);
        Assert.Equal(Sweep, held.ElementId);
        Assert.Equal([Depth], held.Inputs);
        Assert.Equal("formula of the profile of 50", held.Detail);
        var prepared = new FamilyPreparation(model, null, [], null)
        {
            SavedValues = new Dictionary<long, double> { [Depth] = 0.2, [Width] = 3 },
        };
        Assert.Null(prepared.MovedPlane(new Dictionary<long, double> { [Depth] = 0.2, [Width] = 5 }));
        var moved = prepared.MovedPlane(new Dictionary<long, double> { [Depth] = 0.3, [Width] = 3 });
        Assert.Equal(("unsupported-construct", "formula of the profile of 50"), (moved?.Code, moved?.Detail));
        // A type that gives the parameter no number is no type that gives it the saved one.
        Assert.NotNull(prepared.MovedPlane(new Dictionary<long, double> { [Width] = 3 }));
    }

    // Two parameters of the profile that the host drives, and a formula that gives one of them: which value Revit keeps for
    // what they share is not known, so a type is the saved one when the host gives both what the saved type does.
    [Fact]
    public void AFormulaForOneOfSeveralParametersTheHostDrivesHoldsTheProfileAsSaved()
    {
        var rectangle = Rectangle();
        var both = rectangle with
        {
            Parameters = new Dictionary<long, long> { [Inside] = Depth, [Thickness] = Height },
            Records = rectangle.Records with { FormulaParameterIds = new HashSet<long> { Inside } },
        };

        var held = Assert.Single(Built(Swept(both)).HeldPlanes);

        Assert.Equal([.. new[] { Depth, Height }.Order()], held.Inputs);
        Assert.Equal("formula of the profile of 50", held.Detail);
    }

    // A page is told which types the profile is held for: C# writes the refusal of each type that gives the host's parameters other
    // numbers than the saved one, and the page needs no formula.
    [Fact]
    public void ATypeThatMovesTheInputsOfAHeldProfileIsWrittenRefused()
    {
        var rectangle = Rectangle();
        var records = Swept(rectangle with { Records = rectangle.Records with { FormulaParameterIds = new HashSet<long> { Thickness } } });
        var model = Built(records);
        var prepared = new FamilyPreparation(model, new Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace>(), [Sweep], null)
        {
            SavedValues = new Dictionary<long, double> { [Width] = 3, [Height] = 4, [Depth] = 0.2 },
        };
        IReadOnlyDictionary<long, double> Type(double depth) =>
            new Dictionary<long, double> { [Width] = 3, [Height] = 4, [Depth] = depth };

        var (data, _) = FamilyTypeProgram.Describe(prepared, records, [Type(0.2), Type(0.3)], _ => 0, _ => false, 1, 0);

        var types = JsonNode.Parse(data)!["types"]!.AsArray();
        Assert.Null(types[0]!["refusal"]);
        Assert.Equal("unsupported-construct", types[1]!["refusal"]!["code"]!.GetValue<string>());
        Assert.Equal("formula of the profile of 50", types[1]!["refusal"]!["detail"]!.GetValue<string>());
    }

    // A type that gives a text input of a held profile another text than the saved type does is written refused too, from the
    // refusal C# has for it (ElementMeshes.MovedTexts), which the page does not compute.
    [Fact]
    public void ATypeThatMovesATextInputOfAHeldProfileIsWrittenRefused()
    {
        var rectangle = Rectangle();
        var records = Swept(rectangle with { Records = rectangle.Records with { FormulaParameterIds = new HashSet<long> { Thickness } } });
        var prepared = new FamilyPreparation(Built(records), new Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace>(), [Sweep], null)
        {
            SavedValues = new Dictionary<long, double> { [Width] = 3, [Height] = 4, [Depth] = 0.2 },
        };
        IReadOnlyDictionary<long, double> Type() => new Dictionary<long, double> { [Width] = 3, [Height] = 4, [Depth] = 0.2 };
        var moved = new RvtFamilyRefusal("unsupported-construct", "formula of the profile of 50");

        var (data, _) = FamilyTypeProgram.Describe(prepared, records, [Type(), Type()], _ => 0, _ => false, 1, 0, [null, moved]);

        var types = JsonNode.Parse(data)!["types"]!.AsArray();
        Assert.Null(types[0]!["refusal"]);
        Assert.Equal("formula of the profile of 50", types[1]!["refusal"]!["detail"]!.GetValue<string>());
    }

    // The shape computed here and the data written for the page give a type that moves two held planes the same refusal: that of the
    // one whose numbers it moves before that of the one whose text it moves; and a type that moves only a text is refused by both.
    [Fact]
    public void ATypeThatMovesTwoHeldPlanesIsRefusedForTheSameOneOnBothPaths()
    {
        var rectangle = Rectangle();
        var records = Swept(rectangle with { Records = rectangle.Records with { FormulaParameterIds = new HashSet<long> { Thickness } } });
        var model = Built(records) with { HeldPlanes = [new(Sweep, [Depth], "by number"), new(71, [301], "by text")] };
        var prepared = new FamilyPreparation(model, new Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace>(), [Sweep], null)
        {
            SavedValues = new Dictionary<long, double> { [Width] = 3, [Height] = 4, [Depth] = 0.2 },
        };
        var byText = new RvtFamilyRefusal("unsupported-construct", "by text");
        string Detail(RvtFamilyRefusal? refusal) => refusal?.Detail ?? "none";
        string Written(IReadOnlyDictionary<long, double> values)
        {
            var (data, _) = FamilyTypeProgram.Describe(prepared, records, [values], _ => 0, _ => false, 1, 0, [byText]);
            return Detail(JsonNode.Parse(data)!["types"]![0]!["refusal"] is { } written
                ? new RvtFamilyRefusal("", written["detail"]!.GetValue<string>()) : null);
        }
        IReadOnlyDictionary<long, double> Given(double depth) => new Dictionary<long, double> { [Width] = 3, [Height] = 4, [Depth] = depth };

        Assert.Equal("by number", Detail(RvtIO.Meshes.ElementMeshes.ComputeShape(prepared, records, Given(0.3), _ => 0, 0, byText).Refusal));
        Assert.Equal("by number", Written(Given(0.3)));
        Assert.Equal("by text", Detail(RvtIO.Meshes.ElementMeshes.ComputeShape(prepared, records, Given(0.2), _ => 0, 0, byText).Refusal));
        Assert.Equal("by text", Written(Given(0.2)));
    }

    // The same sweep, with the offsets of the profile that parameters give: one place held as saved, the inputs of both.
    [Fact]
    public void AFormulaOfTheProfileAndAnOffsetOfItAreHeldTogether()
    {
        var rectangle = Rectangle();
        var records = Swept(rectangle with { Records = rectangle.Records with { FormulaParameterIds = new HashSet<long> { Thickness } } });
        records = records with
        {
            Associations = [.. records.Associations, new(Sweep, (long)BuiltIns.BuiltInParameter.PROFILE_OFFSET_X, 301)],
        };

        var held = Assert.Single(Built(records).HeldPlanes);

        // The offset parameter moves the profile of a loaded family by itself; the formula alone is what is held.
        Assert.Equal([Depth], held.Inputs);
        // Its refusal names the formula of the profile.
        Assert.Equal("formula of the profile of 50", held.Detail);
    }

    // A sweep whose profile has no formula that matters holds nothing as saved.
    [Fact]
    public void AProfileWithoutAFormulaThatMattersIsHeldNowhere()
    {
        Assert.Empty(Built(Swept(Rectangle())).HeldPlanes);
        var circle = Circle();
        var round = Swept(circle with { Records = circle.Records with { FormulaParameterIds = new HashSet<long> { Inside } } });
        Assert.Empty(Built(round).HeldPlanes);
        var free = Rectangle() with { Parameters = new Dictionary<long, long>() };
        free = free with { Records = free.Records with { FormulaParameterIds = new HashSet<long> { Thickness } } };
        Assert.Empty(Built(Swept(free)).HeldPlanes);
    }

    // The formulas of the profile family are read, and one gives the thickness from what the host drives: the length is then a
    // parameter of its own, which the types of the host are given by calculating those formulas (FamilyProfileValues). Until they
    // are, the profile stays held as saved.
    [Fact]
    public void ALengthThatAFormulaOfTheProfileGivesIsAParameterOfItsOwn()
    {
        var records = Swept(Formulated());

        var model = Built(records);

        var formula = Assert.Single(model.ProfileFormulas);
        var (own, id) = Assert.Single(formula.Synthetic);
        Assert.Equal((Sweep, Thickness, "formula of the profile of 50"), (formula.SweepId, own, formula.HoldDetail));
        Assert.True(id >= FamilyProfileFormulas.FirstSyntheticId);
        Assert.Contains(model.Equations, equation => equation.ParameterId == id);
        Assert.DoesNotContain(model.Equations, equation => equation.ParameterId == Thickness);
        Assert.Equal("formula of the profile of 50", Assert.Single(model.HeldPlanes).Detail);
        var saved = Faces(records, (Width, 3), (Height, 4), (Depth, 0.2), (id, 0.25));
        AssertSameFaces(Faces(Swept(Rectangle()), (Width, 3), (Height, 4), (Depth, 0.2)), saved);
        var thicker = Faces(records, (Width, 3), (Height, 4), (Depth, 0.2), (id, 0.3));
        Assert.False(saved.All(face => thicker.Any(other => FamilySavedState.SameShape(face, other))));
    }

    // Where the formulas of the profile family could not be read, the reason is told by the refusal of the types that move it.
    [Fact]
    public void FormulasThatAreNotReadAreToldByTheDetailOfTheHold()
    {
        var unread = Rectangle();
        unread = unread with
        {
            Records = unread.Records with { FormulaParameterIds = new HashSet<long> { Thickness } },
            FormulasNotRead = "a size table column is in a unit that is not known",
        };

        var model = Built(Swept(unread));

        Assert.Empty(model.ProfileFormulas);
        Assert.Equal("formula of the profile of 50, not read: a size table column is in a unit that is not known",
            Assert.Single(model.HeldPlanes).Detail);
    }

    // A formula for a parameter the host drives is not calculated: what Revit keeps for it is not known. And formulas that are not
    // read are none: the length is the value the host holds.
    [Fact]
    public void AFormulaOfAParameterTheHostDrivesIsNotCalculated()
    {
        var rectangle = Formulated();
        var driven = rectangle with
        {
            Parameters = new Dictionary<long, long> { [Inside] = Depth, [Thickness] = Height },
            Records = rectangle.Records with { FormulaParameterIds = new HashSet<long> { Inside } },
        };
        var unread = Rectangle();
        unread = unread with { Records = unread.Records with { FormulaParameterIds = new HashSet<long> { Thickness } } };

        var held = Built(Swept(driven));
        Assert.Empty(held.ProfileFormulas);
        Assert.Single(held.HeldPlanes);
        var model = Built(Swept(unread));
        Assert.Empty(model.ProfileFormulas);
        Assert.Single(model.HeldPlanes);
    }

    [Fact]
    public void AProfileThatIsNotReadOrNotPlacedOnThePathIsRefused()
    {
        var rectangle = Rectangle();

        AssertRefused(Swept(rectangle, flipped: true, angle: Math.PI / 2), "unsupported-construct", "profile of 50");
        AssertRefused(Swept(rectangle, angle: 0.5), "unsupported-construct", "profile of 50");
        AssertRefused(Swept(rectangle with { Origin = [-0.5, 0, 1] }), "unsupported-construct", "profile of 50");
        AssertRefused(Swept(rectangle with { PlaneX = [0, 0, 1] }), "unsupported-construct", "profile of 50");
        AssertRefused(Swept(rectangle with { Values = new Dictionary<long, double> { [Inside] = 0.2 } }), "unsupported-construct",
            "profile of 50");
        AssertRefused(Swept(rectangle with { Records = rectangle.Records with { UnsupportedContent = ["curve 41"] } }),
            "unsupported-construct", "curve 41");
        // The origin of a profile family is where the planes that define it cross; one drawn elsewhere is not read.
        AssertRefused(Swept(rectangle with
        {
            Records = rectangle.Records with
            {
                Planes = [.. rectangle.Records.Planes, new(9, "RefPlane", 12, [0.5, 0, 0], [1, 0, 0], DefinesOrigin: true)],
            },
        }), "unsupported-construct", "profile of 50");
        AssertRefused(Swept(rectangle with
        {
            Records = rectangle.Records with
            {
                Planes = [.. rectangle.Records.Planes, new(9, "RefPlane", 12, [0, 0, 0], [0.6, 0.8, 0], DefinesOrigin: true)],
            },
        }), "unsupported-construct", "profile of 50");
        // Off the plane of the path, and values that turn the loop inside out.
        AssertRefused(Swept(rectangle with { Origin = [-1, 0.5, 1] }), "unsupported-construct", "profile of 50");
        AssertRefused(Swept(rectangle with { Values = new Dictionary<long, double> { [Inside] = -0.2, [Thickness] = 0.25 } }),
            "unsupported-construct", "degenerate-geometry");
        var swept = Swept(rectangle);
        var sweep = swept.Sweeps![0];
        AssertRefused(swept with { Sweeps = [sweep with { ProfilePlanes = [.. sweep.ProfilePlanes, sweep.ProfilePlanes[0] with { ElementId = 81 }] }] },
            "unsupported-construct", "profile planes of 50");
    }

    // The host takes the places and relations of a loaded profile with the ends of its arcs of any turn, which stand on their circles
    // there as in the family; where a type moves them off the circle, the type is refused.
    [Fact]
    public void AnArcOfAnyTurnInALoadedProfileHasItsEndsOnItsCircleInTheHost()
    {
        var rounded = RoundedRectangle();
        // The same corner, from (0.2, 0.15) to (0.1, 0.25), on a circle of radius 0.2 about a centre off both sides.
        double reach = Math.Sqrt(0.2 * 0.2 - 0.005) / Math.Sqrt(2);
        double[] centre = [0.15 - reach, 0.2 - reach, 0];
        var arc = new FamilyArc(centre, [1, 0, 0], [0, 1, 0], 0.2, Math.Atan2(0.15 - centre[1], 0.2 - centre[0]),
            Math.Atan2(0.25 - centre[1], 0.1 - centre[0]));
        var chamfered = rounded with
        {
            Records = rounded.Records with
            {
                Lines = [.. rounded.Records.Lines.Select(line => line.Id == 45 ? line with { Arc = arc } : line)],
                RadialDimensions = [rounded.Records.RadialDimensions![0] with { Value = 0.2 }],
            },
        };

        var (model, refusal) = FamilyModelBuilder.Build(Swept(chamfered));

        Assert.Null(refusal);
        var ends = model!.ArcEnds.Where(end => end.SourceElementId == 50).ToList();
        Assert.Equal(2, ends.Count);
        // Each end is on the circle of its arc at the positions the file stores: the centre and the radius are the family's own.
        double[] stored = [.. model.Variables.Select(variable => variable.Stored)];
        Assert.All(ends, end => Assert.Equal(stored[end.Radius], Math.Sqrt(Math.Pow(stored[end.U] - stored[end.CenterU], 2)
            + Math.Pow(stored[end.V] - stored[end.CenterV], 2)), 1e-9));
        Assert.Null(FamilySolver.Solve(model, new Dictionary<long, double> { [Width] = 2, [Height] = 2, [Depth] = 0.2 }).Refusal);
    }

    // Laying a profile turns it, which would swap the semi-axes of a part of an ellipse: one in a loaded profile is refused.
    [Fact]
    public void AnEllipseInALoadedProfileIsRefused()
    {
        var rounded = RoundedRectangle();
        var ellipse = new FamilyEllipse([0.1, 0.15, 0], [1, 0, 0], [0, 1, 0], 0.1, 0.1, 0, Math.PI / 2);
        var elliptic = rounded with
        {
            Records = rounded.Records with
            {
                Lines = [.. rounded.Records.Lines.Select(line => line.Id == 45 ? line with { Arc = null, Ellipse = ellipse } : line)],
                Constraints = [.. rounded.Records.Constraints.Where(constraint => constraint.ClassName != "VarSketchArcEndAngleConstrObj"),
                    .. new[] { 2, 5, 6 }.Select(_ => new FamilySketchConstraint(40, "VarSketchAngleConstrObj"))],
                Dimensions =
                [
                    .. rounded.Records.Dimensions,
                    SyntheticFamily.Linear(38, 0, 12, [(45, 6, -1), (45, 5, -1)], [1], [-1], [0.1]),
                    SyntheticFamily.Linear(39, 1, 12, [(45, 7, -1), (45, 4, -1)], [1], [-1], [0.1]),
                ],
                RadialDimensions = [],
                ArcEndAngles = [],
                EllipseAngles = [new(40, 45, 2, Math.PI / 2), new(40, 45, 5, 0), new(40, 45, 6, Math.PI / 2)],
            },
        };

        AssertRefused(Swept(elliptic), "unsupported-construct", "ellipse in the profile of 50");
    }

    // A side of the profile that an angle holds at its slope is laid with the profile; the label of that angle would have to be a
    // parameter the host gives, which is not read: the sweep is refused, not laid at the slope the family was saved with.
    // A label that no type changes holds the slope as the lock does.
    [Theory]
    [InlineData(-1L)]
    [InlineData(203L)]
    public void ALabelOfAnAngleThatNoTypeChangesHoldsTheSideAsALockDoes(long label)
    {
        var locked = Faces(Swept(Leaning(-1)), (Width, 3), (Height, 4), (Depth, 0.3));

        AssertSameFaces(locked, Faces(Swept(Leaning(label)), (Width, 3), (Height, 4), (Depth, 0.3)));
    }

    // Only a segment that is read is taken for a lock: the flags of any other are not known to mean what a lock does.
    [Theory]
    [InlineData(2L)]
    [InlineData(3L)]
    [InlineData(255L)]
    public void ALabelOfAnAngleOfASegmentThatIsNotReadIsRefused(long segment)
    {
        var profile = Leaning(203);
        var angle = profile.Records.AngularDimensions![0] with { SegmentFlags = segment };

        var (model, refusal) = FamilyModelBuilder.Build(Swept(profile with
        {
            Records = profile.Records with { AngularDimensions = [angle] },
        }));

        Assert.Null(model);
        Assert.Equal(("unsupported-construct", "profile of 50: unrecognized-reference AngularDim 37"), (refusal!.Code, refusal.Detail));
    }

    // A formula that is not read may give the label anything in another type.
    [Fact]
    public void ALabelOfAnAngleWhoseFormulaIsNotReadIsRefused()
    {
        var profile = Leaning(203);

        var (model, refusal) = FamilyModelBuilder.Build(Swept(profile with
        {
            Records = profile.Records with { FormulaParameterIds = new HashSet<long> { 203 } },
        }));

        Assert.Null(model);
        Assert.Equal(("unsupported-construct", "angle of 37 in the profile of 50"), (refusal!.Code, refusal.Detail));
    }

    // The document of the profile may hold another type than the one the sweep uses: the slope drawn is then not the one the symbol
    // gives, whether the host drives the label or not, and a label the symbol holds no angle for is not known to be the drawn one.
    [Theory]
    [InlineData(2.0, false, "angle of 37 in the profile of 50")]
    [InlineData(2.0, true, "angle of 37 in the profile of 50")]
    [InlineData(null, false, "profile of 50: underdetermined 203")]
    [InlineData(null, true, "profile of 50: underdetermined 203")]
    public void ALabelOfAnAngleThatTheSymbolDoesNotHoldAsDrawnIsRefused(double? tangent, bool driven, string detail)
    {
        const long Lean = 203, Given = 305;
        var profile = Leaning(Lean);
        var values = new Dictionary<long, double>(profile.Values);
        values.Remove(Lean);
        if (tangent is double held) values[Lean] = Math.Atan(held);
        var parameters = new Dictionary<long, long>(profile.Parameters);
        if (driven) parameters[Lean] = Given;

        var (model, refusal) = FamilyModelBuilder.Build(Swept(profile with { Values = values, Parameters = parameters }));

        Assert.Null(model);
        Assert.Equal(("unsupported-construct", detail), (refusal!.Code, refusal.Detail));
    }

    // Where the host gives the label, only the types that give it the angle of the file are computed.
    [Theory]
    [InlineData(3, null)]
    [InlineData(2, "inconsistent")]
    public void ALabelOfAnAngleThatTheHostGivesKeepsOnlyTheSavedSlope(double tangent, string? code)
    {
        const long Lean = 203, Given = 305;
        var profile = Leaning(Lean);

        var computed = Compute(Swept(profile with
        {
            Parameters = new Dictionary<long, long>(profile.Parameters) { [Lean] = Given },
        }), (Width, 2), (Height, 2), (Depth, 0.2), (Given, Math.Atan(tangent)));

        Assert.Equal(code, computed.Refusal?.Code);
    }

    // So does a label that a formula calculates from what the host gives: what it calculates is checked in each type.
    [Theory]
    [InlineData(3, null)]
    [InlineData(2, "inconsistent")]
    public void ALabelOfAnAngleThatFollowsTheHostKeepsOnlyTheSavedSlope(double tangent, string? code)
    {
        const long Lean = 203;
        var profile = Leaning(Lean);

        var model = Built(Swept(profile with
        {
            Records = profile.Records with { FormulaParameterIds = new HashSet<long> { Lean } },
            Formulas = new((given, _) => (new Dictionary<long, double> { [Lean] = Math.Atan(given(Inside)!.Value * 15) }, null),
                new HashSet<long>())
            { CalculatedFrom = _ => new HashSet<long> { Lean } },
        }));

        var (own, id) = Assert.Single(Assert.Single(model.ProfileFormulas).Synthetic);
        Assert.Equal(Lean, own);
        var solution = FamilySolver.Solve(model,
            new Dictionary<long, double> { [Width] = 2, [Height] = 2, [Depth] = 0.2, [id] = Math.Atan(tangent) });
        Assert.Equal(code, solution.Refusal?.Code);
    }

    // A profile no dimension drives or holds keeps the shape it was saved with: its relations check it, nothing moves it.
    [Fact]
    public void AProfileNothingGivesAnythingKeepsItsSavedShape()
    {
        var rectangle = Rectangle();
        var bare = rectangle with { Records = rectangle.Records with { Dimensions = [] } };

        var faces = Faces(Swept(bare), (Width, 2), (Height, 2), (Depth, 0.2));

        // The cap where the path starts has the drawing as it was saved: 0.25 wide and 0.3 high.
        AssertCorners(Assert.Single(faces, face => face.Normal[2] < -0.5 && face.OuterVertices!.All(p => Math.Abs(p[2]) < 1e-9 && p[0] < 0)), 0, 1,
            [(-1.1, 0), (-0.85, 0), (-0.85, 0.3), (-1.1, 0.3)]);
    }

    // The side faces 1 to 4 of the bare rectangle on the left, upper and right segment of the path, by its inner side (42), and on the
    // left one by its top (43), which is level with the plane of the path.
    private static FamilyLoadedProfile WithSides(FamilyLoadedProfile profile) => profile with
    {
        Sides = new Dictionary<int, FamilySideFace> { [1] = new(42, 61), [2] = new(42, 62), [3] = new(42, 63), [4] = new(43, 61) },
    };

    private static FamilyLoadedProfile Bare() => WithSides(Rectangle() with { Records = Rectangle().Records with { Dimensions = [] } });

    // The inner side is 0.15 inside the path in every type: a segment held by that face where its own line was held to a plane
    // stands where it did.
    [Theory]
    [InlineData(30, 1, 2, 0, false)]
    [InlineData(32, 2, 8, 2, true)]
    [InlineData(31, 3, 3, 0, true)]
    public void ASideFaceOfALoadedProfileStandsAtItsDistanceFromThePath(int alignment, int tag, int plane, int axis, bool faceFirst)
    {
        (int, int, int) face = (Sweep, tag, -1), datum = (plane, 0, -1);
        var held = Swept(Bare()).Without(alignment).Add(SyntheticFamily.Linear(alignment, axis, 12,
            faceFirst ? [face, datum] : [datum, face], [1], [-1], [0.15]));

        AssertSameFaces(Faces(Swept(Bare()), (Width, 3), (Height, 4), (Depth, 0.2)), Faces(held, (Width, 3), (Height, 4), (Depth, 0.2)));
    }

    // The top is 0.3 from the plane of the path, which stays: a type that moves a plane held to it is refused.
    [Theory]
    [InlineData(0.3, null)]
    [InlineData(0.5, "inconsistent")]
    public void AFaceLevelWithThePathStandsAtItsDistanceFromItsPlane(double offset, string? code)
    {
        var records = Swept(Bare());
        records = (records with { Planes = [.. records.Planes, new(9, "RefPlane", 12, [0, 0.3, 0], [0, 1, 0])] })
            .Add(SyntheticFamily.Linear(40, 1, 8, [(4, 0, -1), (9, 0, -1)], [0], [Offset], [0.3]))
            .Add(SyntheticFamily.Alignment(41, 1, (9, 0, -1), (Sweep, 4, -1)));

        Assert.Equal(code, Compute(records, (Width, 2), (Height, 2), (Depth, 0.2), (Offset, offset)).Refusal?.Code);
    }

    // A face the history does not name is not read.
    [Fact]
    public void AFaceOfALoadedProfileTheHistoryDoesNotNameIsUnrecognized() =>
        AssertRefused(Swept(Bare()).Add(SyntheticFamily.Linear(40, 0, 12, [(2, 0, -1), (Sweep, 9, -1)], [1], [-1], [0.15])),
            "unrecognized-reference", "tag 9 of element 50");

    // Where the host drives the profile, its inner side stands at the 0.2 the host gives it, not at the 0.15 it was saved at: a
    // plane held at the saved distance from that face is refused, one held at the given distance is not.
    [Theory]
    [InlineData(0.2, null)]
    [InlineData(0.15, "inconsistent")]
    public void AFaceOfAProfileTheHostDrivesStandsWhereTheHostPutsIt(double distance, string? code)
    {
        var records = Swept(WithSides(Rectangle())).Add(SyntheticFamily.Linear(40, 0, 12, [(2, 0, -1), (Sweep, 1, -1)], [1], [-1], [distance]));

        Assert.Equal(code, Compute(records, (Width, 2), (Height, 2), (Depth, 0.2)).Refusal?.Code);
    }

    // So do its sides on the other legs, and its top: a plane aligned to the face and held by a parameter is accepted only where the
    // drawn faces have it. The type gives the profile another depth than the saved one, so that a wrong way shows.
    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 2)]
    [InlineData(3, 0)]
    [InlineData(4, 1)]
    public void AFaceOfAProfileTheHostDrivesIsWhereItIsDrawnOnEachLeg(int tag, int axis)
    {
        const double saved = 0.2, depth = 0.25;
        var driven = Swept(WithSides(Rectangle()));
        double At(double inside) => tag switch { 1 => -1 + inside, 2 => 2 - inside, 3 => 1 - inside, _ => 0.25 };
        double[] origin = [0, 0, 0], normal = [0, 0, 0];
        (origin[axis], normal[axis]) = (At(saved), 1);
        var datum = axis switch { 0 => (3, 0, -1), 1 => (4, 0, -1), _ => (7, 0, -1) };
        double stands = driven.Planes.Single(plane => plane.ElementId == datum.Item1).Origin[axis];
        double From(double place) => Math.Abs(place - stands);
        var records = (driven with { Planes = [.. driven.Planes, new(9, "RefPlane", 12, origin, normal)] })
            .Add(SyntheticFamily.Linear(40, axis, 8, [datum, (9, 0, -1)], [0], [Offset], [From(At(saved))]))
            .Add(SyntheticFamily.Alignment(41, axis, (9, 0, -1), (Sweep, tag, -1)));
        (long, double)[] type = [(Width, 2), (Height, 2), (Depth, depth)];

        var drawn = Faces(records, [.. type, (Offset, From(At(depth)))]);

        Assert.Contains(drawn, face => Math.Abs(Math.Abs(face.Normal[axis]) - 1) < 1e-9 && face.OuterVertices!.All(p => Math.Abs(p[axis] - At(depth)) < 1e-9));
        if (tag != 4) Assert.Equal("inconsistent", Compute(records, [.. type, (Offset, From(At(saved)))]).Refusal?.Code);
    }

    // The left side of the path is held by nothing but the face of the profile, which the sweep owns and which the profile lays
    // where the host's depth puts it: no checked element holds the group, so it does not stay where it is stored.
    [Fact]
    public void AFaceOfAProfileTheHostDrivesIsNotHeldByTheSweepThatOwnsIt()
    {
        var driven = Swept(WithSides(Rectangle())).Without(30).Add(SyntheticFamily.Alignment(41, 0, (61, 0, -1), (Sweep, 1, -1)));

        Assert.DoesNotContain(Built(driven).Stays, stay => !stay.Verified && stay.ElementId == Sweep);
    }

    // Where an older element than the sweep, a line of its path here, is what the group stays by, nothing shows that it gives way to
    // the profile: the group keeps its stay.
    [Fact]
    public void AFaceOfAProfileHeldByAnOlderUncheckedElementKeepsItsStay()
    {
        var driven = Swept(WithSides(Rectangle())).Without(30).Add(SyntheticFamily.Alignment(41, 0, (61, 0, -1), (Sweep, 1, -1)))
            with { SourceIds = new Dictionary<int, long> { [61] = 10 } };

        Assert.Contains(Built(driven).Stays, stay => !stay.Verified && stay.ElementId == 61);
    }

    // A plane aligned to the face of a profile the host drives is placed by the profile, not held where it is stored; an equality
    // that centres a connector of a form no type draws between that plane and another is left out only where the planes stand where
    // the family puts them, which the profile does not say: the dimension may be what moves the plane, so it is refused as before.
    [Fact]
    public void AnEqualityThatCentresAConnectorBetweenAPlaneOfAProfileFaceIsRefused()
    {
        const int plane = 55, connector = 90;
        var driven = Swept(WithSides(Rectangle())).Without(30).Add(SyntheticFamily.Alignment(41, 0, (61, 0, -1), (Sweep, 1, -1)));
        driven = (driven with { Planes = [.. driven.Planes, new(plane, "RefPlane", 12, [-1, 0, 0], [1, 0, 0])] })
            .Add(SyntheticFamily.Alignment(42, 0, (plane, 0, -1), (Sweep, 1, -1)));
        driven = driven with
        {
            UndrawnForms = new HashSet<int> { 85 },
            Connectors = new Dictionary<int, FamilyConnectorRecord>
            {
                [connector] = new(85, new Dictionary<int, double[]> { [1] = [1, 0, 0], [2] = [0, 1, 0] }, false, true),
            },
        };

        Assert.Null(Built(driven).Stays.FirstOrDefault(stay => !stay.Verified && stay.ElementId == Sweep));
        AssertRefused(driven.Add(SyntheticFamily.Linear(37, 0, 136, [(plane, 0, -1), (connector, 1, -1), (3, 0, -1)], [2, 2], [-1, -1], [1, 1])),
            "unrecognized-reference", $"element {connector}");
    }

    // Corners that no join of the sketch makes are closed by where the lines end; where a parameter could move one line and not
    // the other, the type is refused.
    [Fact]
    public void ACornerNoJoinMakesIsRefusedWhereAParameterDrivesTheProfile()
    {
        var rectangle = Rectangle();

        AssertRefused(Swept(rectangle with { UnjoinedCorners = 1 }), "unsupported-construct", "corners of the profile of 50 no join makes");
    }

    [Fact]
    public void LinesThatEndTogetherAreJoinedWhereEachEndMeetsOneOther()
    {
        FamilySketchLine Line(int id, double x1, double y1, double x2, double y2) => new(id, 40, true, [x1, y1, 0], [x2, y2, 0]);
        FamilyProfileCurve Curve(int id) => new(id, false);
        var lines = new[] { Line(1, 0, 0, 1, 0), Line(2, 1, 0, 1, 1), Line(3, 1, 1, 0, 1), Line(4, 0, 1, 0, 0) };
        (IReadOnlyList<FamilyProfileCurve>, bool)[] open = [.. lines.Select(line => ((IReadOnlyList<FamilyProfileCurve>)[Curve(line.Id)], false))];

        var joined = FamilyRelationReader.JoinByEnds(lines, open)!;

        Assert.Equal([new FamilySketchJoint(1, 0, 4, 1), new(1, 1, 2, 0), new(2, 1, 3, 0), new(3, 1, 4, 0)],
            joined.OrderBy(join => join.LineId).ThenBy(join => join.End));
    }

    [Fact]
    public void AnEndThatMeetsTwoOthersIsNotJoined()
    {
        FamilySketchLine Line(int id, double x1, double y1, double x2, double y2) => new(id, 40, true, [x1, y1, 0], [x2, y2, 0]);
        var lines = new[] { Line(1, 0, 0, 1, 0), Line(2, 1, 0, 1, 1), Line(3, 1, 0, 2, 0) };
        (IReadOnlyList<FamilyProfileCurve>, bool)[] open = [.. lines.Select(line => ((IReadOnlyList<FamilyProfileCurve>)[new FamilyProfileCurve(line.Id, false)], false))];

        Assert.Null(FamilyRelationReader.JoinByEnds(lines, open));
    }

    private static void AssertSameFaces(IReadOnlyList<GeoFace> expected, IReadOnlyList<GeoFace> actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        var left = actual.ToList();
        foreach (var face in expected)
        {
            int found = left.FindIndex(candidate => FamilySavedState.SameShape(face, candidate));
            Assert.True(found >= 0, $"no face with normal {string.Join(" ", face.Normal)} through "
                + string.Join(" ", face.OuterVertices!.Select(p => $"({p[0]:0.###} {p[1]:0.###} {p[2]:0.###})")));
            left.RemoveAt(found);
        }
    }
}

/// <summary>The sweep of <see cref="SyntheticSweep.Pi"/> with its profile drawn by a profile family: the origin of the drawing
/// goes to the middle of the left side of the path, its x to the side and its y along the normal of the path.</summary>
internal static class SyntheticLoadedProfile
{
    /// <summary>Parameters of the profile family: how far the profile reaches inside the path (the host drives it with its
    /// depth) and how thick it is (the host leaves it).</summary>
    public const long Inside = 201, Thickness = 202;

    public static FamilyRecords Swept(FamilyLoadedProfile profile, bool flipped = false, double angle = 0)
    {
        var pi = Pi();
        var sweep = pi.Sweeps![0];
        return pi with
        {
            Lines = [.. pi.Lines.Where(line => line.SketchId == 60)],
            Joints = [.. pi.Joints.Where(joint => joint.LineId < 70)],
            Constraints = [new(60, "VarSketchPPConstrObj")],
            Dimensions = [.. pi.Dimensions.Where(dimension => dimension.Id < 80)],
            Referrers = [.. pi.Referrers.Where(referrer => referrer.RecordId is not (81 or 82 or 90) && referrer.TargetId != 70)],
            Sweeps = [sweep with
            {
                ProfileSketchId = 0, ProfileOrigin = profile.Origin, Loops = [],
                ProfilePlanes = [new(80, "ProfileRefPlane", 12, profile.Origin, [0, 0, 1])],
                SideFaces = new Dictionary<int, FamilySideFace>(),
                Loaded = profile with { Flipped = flipped, Angle = angle },
            }],
        };
    }

    /// <summary>From 0.1 outside the origin to <see cref="Inside"/> inside it, <see cref="Thickness"/> thick: drawn 0.15 and 0.3,
    /// given 0.2 and 0.25 by the host.</summary>
    public static FamilyLoadedProfile Rectangle() => Profile(
        [
            Straight(41, -0.1, 0, 0.15, 0), Straight(42, 0.15, 0, 0.15, 0.3), Straight(43, 0.15, 0.3, -0.1, 0.3),
            Straight(44, -0.1, 0.3, -0.1, 0),
        ],
        [new(41, 1, 42, 0), new(42, 1, 43, 0), new(43, 1, 44, 0), new(44, 1, 41, 0)],
        [new(40, "VarSketchPPConstrObj"), new(40, "VarSketchHorVerConstrObj")],
        [
            SyntheticFamily.Alignment(31, 1, (4, 0, -1), (41, 0, -1)),
            SyntheticFamily.Linear(32, 0, 8, [(1, 0, -1), (42, 0, -1)], [0], [Inside], [0.15]),
            SyntheticFamily.Linear(33, 0, 12, [(44, 0, -1), (1, 0, -1)], [1], [-1], [0.1]),
            SyntheticFamily.Linear(34, 1, 8, [(41, 0, -1), (43, 0, -1)], [0], [Thickness], [0.3]),
        ],
        [(41, false), (42, false), (43, false), (44, false)],
        new() { [Inside] = 0.2, [Thickness] = 0.25 });

    /// <summary>The rectangle with its right side leaning, from 0.15 at the bottom to 0.05 at the top, held at that slope by a
    /// locked angle to the lower plane; <paramref name="label"/> labels the angle, or is -1 for none.</summary>
    public static FamilyLoadedProfile Leaning(long label)
    {
        var rectangle = Rectangle();
        var records = rectangle.Records;
        var values = new Dictionary<long, double>(rectangle.Values);
        if (label != -1) values[label] = Math.Atan(3);
        return rectangle with
        {
            Records = records with
            {
                Lines = [.. records.Lines.Select(line => line.Id switch
                {
                    42 => line with { End = [0.05, 0.3, 0] },
                    43 => line with { Start = [0.05, 0.3, 0] },
                    _ => line,
                })],
                Constraints =
                [
                    new(40, "VarSketchPPConstrObj"),
                    .. new[] { 41, 43, 44 }.Select(id => new FamilySketchConstraint(40, "VarSketchHorVerConstrObj", id)),
                ],
                Dimensions =
                [
                    .. records.Dimensions.Where(dimension => dimension.Id != 32),
                    SyntheticFamily.Linear(32, 0, 8, [(1, 0, -1), (42, 0, 0)], [0], [Inside], [0.15]),
                ],
                AngularDimensions =
                [
                    new(37, [new(42, 0, -1), new(4, 0, -1)], label, Math.Atan(3), 12, FamilyRules.LockedSegmentFlag, false),
                ],
                Referrers = [.. records.Referrers, new(37, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", 42)],
            },
            Values = values,
        };
    }

    /// <summary>Formulas that give <see cref="Thickness"/> as five fourths of <see cref="Inside"/>: 0.25 where the drawing reaches
    /// 0.2, as it was saved. What they are given is <paramref name="seen"/>, by parameter.</summary>
    public static FamilyLoadedFormulas Fourths(Action<Func<long, double?>, Func<long, string?>>? seen = null,
        IReadOnlySet<long>? reporting = null) => new((given, text) =>
    {
        seen?.Invoke(given, text);
        if (given(Inside) is not double inside) return (null, new RvtFamilyRefusal("underdetermined", Inside.ToString()));
        return (new Dictionary<long, double> { [Inside] = inside, [Thickness] = inside * 1.25 }, null);
    }, reporting ?? new HashSet<long>());

    /// <summary>The rectangle with a formula for its thickness, which the host does not drive, and the formulas that calculate it.</summary>
    public static FamilyLoadedProfile Formulated(FamilyLoadedFormulas? formulas = null)
    {
        var rectangle = Rectangle();
        return rectangle with
        {
            Records = rectangle.Records with { FormulaParameterIds = new HashSet<long> { Thickness } },
            Formulas = formulas ?? Fourths(),
        };
    }

    /// <summary>The rectangle 0.25 thick and reaching 0.2, with its upper inner corner rounded by a quarter of radius 0.1.</summary>
    public static FamilyLoadedProfile RoundedRectangle()
    {
        var arc = new FamilyArc([0.1, 0.15, 0], [1, 0, 0], [0, 1, 0], 0.1, 0, Math.PI / 2);
        return Profile(
            [
                Straight(41, -0.1, 0, 0.2, 0), Straight(42, 0.2, 0, 0.2, 0.15), new(45, 40, false, [0.2, 0.15, 0], [0.1, 0.25, 0], arc),
                Straight(43, 0.1, 0.25, -0.1, 0.25), Straight(44, -0.1, 0.25, -0.1, 0),
            ],
            [new(41, 1, 42, 0), new(42, 1, 45, 0), new(45, 1, 43, 0), new(43, 1, 44, 0), new(44, 1, 41, 0)],
            [new(40, "VarSketchPPConstrObj"), new(40, "VarSketchHorVerConstrObj"), new(40, "VarSketchArcEndAngleConstrObj")],
            [
                SyntheticFamily.Alignment(31, 1, (4, 0, -1), (41, 0, -1)),
                SyntheticFamily.Linear(32, 0, 8, [(1, 0, -1), (42, 0, -1)], [0], [Inside], [0.2]),
                SyntheticFamily.Linear(33, 0, 12, [(44, 0, -1), (1, 0, -1)], [1], [-1], [0.1]),
                SyntheticFamily.Linear(34, 1, 8, [(41, 0, -1), (43, 0, -1)], [0], [Thickness], [0.25]),
                // The corner follows the inner side: each end of the arc is 0.1 from the side across it.
                SyntheticFamily.Linear(35, 0, 12, [(45, 0, 1), (42, 0, -1)], [1], [-1], [0.1]),
                SyntheticFamily.Linear(36, 1, 12, [(45, 0, 0), (43, 0, -1)], [1], [-1], [0.1]),
            ],
            [(41, false), (42, false), (45, false), (43, false), (44, false)],
            new() { [Inside] = 0.2, [Thickness] = 0.25 },
            [new(40, 45, 0), new(40, 45, 1)], [new(37, new(45, 0, -1), -1, 0.1, 12, 1, false, 0)]);
    }

    /// <summary>A circle about the origin as a file has it, one closed arc and its two halves; the host drives its diameter.</summary>
    public static FamilyLoadedProfile Circle()
    {
        FamilyArc Half(double from) => new([0, 0, 0], [1, 0, 0], [0, 1, 0], 0.075, from, from + Math.PI);
        double[] East = [0.075, 0, 0], West = [-0.075, 0, 0];
        return Profile(
            [
                new(47, 40, false, East, East, Half(0) with { EndAngle = 0 }),
                new(-1, 40, false, East, West, Half(0), 47), new(-2, 40, false, West, East, Half(Math.PI), 47),
            ],
            [new(-1, 1, -2, 0), new(-2, 1, -1, 0)],
            [new(40, "VarSketchPPConstrObj")],
            [SyntheticFamily.Alignment(31, 1, (4, 0, -1), (47, 1, -1)), SyntheticFamily.Alignment(32, 0, (1, 0, -1), (47, 1, -1))],
            [(-1, false), (-2, false)],
            new() { [Inside] = 0.2 },
            radials: [new(37, new(47, 0, -1), Inside, 0.15, 12, 0, false, 9)]);
    }

    private static FamilySketchLine Straight(int id, double x1, double y1, double x2, double y2) =>
        new(id, 40, true, [x1, y1, 0], [x2, y2, 0]);

    private static FamilyLoadedProfile Profile(FamilySketchLine[] lines, FamilySketchJoint[] joints, FamilySketchConstraint[] constraints,
        FamilyDimensionRecord[] dimensions, (int Line, bool Reversed)[] loop, Dictionary<long, double> values,
        FamilyArcEndAngle[]? endAngles = null, FamilyRadialDimension[]? radials = null)
    {
        var records = new FamilyRecords(dimensions, lines, joints, constraints,
            [new(1, "RefPlane", 1, [0, 0, 0], [1, 0, 0]), new(4, "RefPlane", 4, [0, 0, 0], [0, 1, 0])], [],
            [new(40, "VarSketch", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", lines[0].Id)],
            [], new HashSet<long>(), [], radials, endAngles);
        return new(records, 40, [[.. loop.Select(curve => new FamilyProfileCurve(curve.Line, curve.Reversed))]],
            [-1, 0, 1], [1, 0, 0], [0, 1, 0], false, 0, new Dictionary<long, long> { [Inside] = Depth }, values);
    }
}
