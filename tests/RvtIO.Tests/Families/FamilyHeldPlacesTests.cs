using RvtIO.Families;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests.Families;

// Where the loaded family of an instance places what the host holds of it (FamilyHeldPlaces.Sources).
public sealed class FamilyHeldPlacesTests
{
    private const int Instance = 70, SymbolId = 71, CentreFrontBack = 4;
    private const long Loaded = 999;

    // The stand the file gives the instance lays the axes of the loaded family along y, -x and z of the host; a profile turned by
    // its symbol turns what the family draws, so the stand it is placed with (FamilyNested.Turned) lays them differently.
    private static readonly double[][] Stood = [[0, -1, 0], [1, 0, 0], [0, 0, 1]];
    private static readonly double[][] Turned = [[0, -1, 0], [0, 0, 1], [-1, 0, 0]];

    // A plane of the loaded family across its y axis, which the host dimensions along x: it is the stand the file gives the
    // instance that lays it there, whether or not the placement of the instance is turned.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APlaneIsFoundWhereTheStandTheFileGivesLaysIt(bool turned)
    {
        var (host, shape, placement) = Setup(Stood, turned ? Turned : Stood);

        var source = Assert.Single(FamilyHeldPlaces.Sources(host, placement, Held(axis: 0), shape, LoadedRecords()) ?? []);

        Assert.Equal(shape.Model.Places[(CentreFrontBack, 1)], source.Variable);
        Assert.Equal(1, source.Sign);
        Assert.Equal(0, source.Stored);
    }

    // The stand of the placement does not say where a plane is: where the file's stand lays no plane across the axis of the
    // dimension, none is found, though a turned placement would lay one there.
    [Fact]
    public void APlaneTheStandTheFileGivesDoesNotLayAcrossTheAxisIsNotFound()
    {
        var (host, shape, placement) = Setup([[1, 0, 0], [0, 1, 0], [0, 0, 1]], Stood);

        Assert.Null(FamilyHeldPlaces.Sources(host, placement, Held(axis: 0), shape, LoadedRecords()));
    }

    // A half turn of the profile lays the axis along the same host axis the other way round; that it turns the planes of the
    // loaded family too is not known, so a hold of one is not sourced.
    [Fact]
    public void APlaneOfAProfileTurnedAHalfTurnIsNotFound()
    {
        var (host, shape, placement) = Setup(Stood, [[0, -1, 0], [-1, 0, 0], [0, 0, -1]]);

        Assert.Null(FamilyHeldPlaces.Sources(host, placement, Held(axis: 0), shape, LoadedRecords()));
    }

    // A face of the stored shape lies at the origin of the instance and the point the symbol gives it; an instance that no type
    // shows stands at no point of the host, so its face is measured from its own origin, as the offsets are.
    [Theory]
    [InlineData(false, 7)]
    [InlineData(true, 2)]
    public void AFaceOfAnInstanceNoTypeShowsIsMeasuredFromItsOwnOrigin(bool standIn, double expected)
    {
        const int Face = 17;
        var (host, shape, placement) = Setup(Stood, Stood);
        host = host with
        {
            Symbols = [host.Symbols![0] with
            {
                Faces = new Dictionary<int, FamilyLocalPlane> { [Face] = new([0, 2, 0], [0, 1, 0]) },
            }],
            Instances = [host.Instances![0] with { Origin = [5, 0, 0] }],
        };
        var held = new FamilyHeldPlane(Instance, [], $"face {Face} of instance {Instance} measured by 1")
        {
            Offsets = [new(Face, 0, 0, 0)],
        };

        var source = Assert.Single(FamilyHeldPlaces.Sources(host, standIn ? placement with { Origin = [] } : placement, held, shape, LoadedRecords()) ?? []);

        // The symbol point (0, 2, 0) is laid along x by the stand: -y of the family goes to x.
        Assert.Equal(expected, source.Plane!.Origin[0], 1e-9);
    }

    // The start of a line of the loaded family that its own planes hold at its origin is that origin, where a turned stand lays
    // the line across no axis of the host. Each of the three planes that hold it, and the line that is measured, has to stay.
    private const int Start = 101, Along = 102, Third = 103, SketchOfStart = 100, Across = 901, Front = 902, Pin = 903, LineTag = 5;
    private const long LineNumber = 3001;
    private static readonly double Turn = 40 * Math.PI / 180;

    private static FamilyRecords AtOrigin(Func<FamilyRecords, FamilyRecords>? change = null)
    {
        var leaf = SyntheticFamily.Leaf();
        var nested = leaf with
        {
            Planes = [.. leaf.Planes, new(Across, "RefPlane", 12, [0, 0, 0], [1, 0, 0], Pinned: true), new(Front, "RefPlane", 12, [0, 0, 0], [0, 1, 0], Pinned: true),
                new(Pin, "RefPlane", 12, [0, 0, 0], [0, 0, 1], Pinned: true)],
            // The measured line runs along x in the plane across y; the other along y in the plane across x, from the same point.
            Lines = [.. leaf.Lines, new(Start, SketchOfStart, true, [0, 0, 0], [1, 0, 0]), new(Along, SketchOfStart, true, [0, 0, 0], [0, 1, 0])],
            Joints = [.. leaf.Joints, new(Start, 0, Along, 0)],
            Dimensions = [.. leaf.Dimensions, SyntheticFamily.Alignment(301, 1, (Start, 0, -1), (Front, 0, -1)), SyntheticFamily.Alignment(302, 0, (Along, 0, -1), (Across, 0, -1))],
            SketchPlanes = new Dictionary<int, FamilySketchPlane> { [SketchOfStart] = new([0, 0, 1], null) },
            Numbered = new Dictionary<long, int> { [LineNumber] = Start },
        };
        return change == null ? nested : change(nested);
    }

    private static List<FamilyHeldPlaces.Source>? LineSources(FamilyRecords nested, bool planesOnly = false)
    {
        var (host, shape, placement) = Setup([[Math.Cos(Turn), Math.Sin(Turn), 0], [-Math.Sin(Turn), Math.Cos(Turn), 0], [0, 0, 1]], Stood);
        var (model, refusal) = FamilyModelBuilder.Build(nested);
        Assert.True(refusal is null, refusal?.Detail);
        shape = new NestedShape { Link = shape.Link, Model = model!, Formulas = shape.Formulas, TypeValues = shape.TypeValues, PlanesOnly = planesOnly };
        host = host with
        {
            Symbols = [host.Symbols![0] with
            {
                Lines = new Dictionary<int, FamilyLocalLine> { [LineTag] = new([0, 0, 0], [1, 0, 0]) },
                LineNumbers = new Dictionary<int, long> { [LineTag] = LineNumber },
            }],
        };
        var held = new FamilyHeldPlane(Instance, [], $"line {LineTag} of instance {Instance} measured by 1") { Offsets = [new(LineTag, 0, 0, 0)] };
        return FamilyHeldPlaces.Sources(host, placement, held, shape, nested);
    }

    [Fact]
    public void TheStartOfALineHeldAtTheOriginIsTheOriginOfTheInstance()
    {
        var source = Assert.Single(LineSources(AtOrigin()) ?? []);

        Assert.True(source.Datum!.Stays);
        Assert.Null(source.Variable);
        Assert.Equal(0, source.Stored);
    }

    // A model of the planes alone names no line, so it does not say that the planes holding one stay.
    [Fact]
    public void TheStartOfALineIsNotPlacedByThePlanesAlone() => Assert.Null(LineSources(AtOrigin(), planesOnly: true));

    // A relation that names one line twice says nothing of a plane: the others still hold the line.
    [Theory]
    [InlineData(Start)]
    [InlineData(Along)]
    public void AnAlignmentOfALineToItselfHoldsNothing(int line)
    {
        var records = AtOrigin(nested => nested with { Dimensions = [.. nested.Dimensions, SyntheticFamily.Alignment(305, 1, (line, 0, -1), (line, 0, -1))] });

        Assert.Single(LineSources(records) ?? []);
    }

    // The reference such an alignment lacks is no element of the file, whatever element has the number 0.
    [Fact]
    public void AnAlignmentOfALineToItselfIsNotTakenForAPlaneNumberedZero()
    {
        var records = AtOrigin(nested => nested with
        {
            Planes = [.. nested.Planes, new(0, "RefPlane", 12, [0, 0, 0], [1, 0, 0], Pinned: true)],
            Dimensions = [.. nested.Dimensions.Where(dimension => dimension.Id != 302), SyntheticFamily.Alignment(302, 0, (Along, 0, -1), (Along, 0, -1))],
        });

        Assert.Null(LineSources(records));
    }

    public static TheoryData<string> NotHeldAtTheOrigin() => new()
    {
        "the sketch plane follows a plane that moves", "a plane that does not stay", "a plane not through the origin",
        "a line that crosses its plane", "a line not at the origin", "a dimension of unknown flags", "an alignment not locked",
        "the measured line is not held", "no joint to the other line", "a joint of the other ends", "an alignment to a part of a plane", "a centre plane a dimension moves",
    };

    [Theory]
    [MemberData(nameof(NotHeldAtTheOrigin))]
    public void ALineThatNothingHoldsAtTheOriginIsNotTakenForTheOrigin(string what)
    {
        var nested = AtOrigin(records => what switch
        {
            "the sketch plane follows a plane that moves" => records with
            {
                SketchPlanes = new Dictionary<int, FamilySketchPlane> { [SketchOfStart] = new([0, 0, 1], new(2, -1, -1)) },
            },
            "a plane that does not stay" => records with { Planes = [.. records.Planes.Select(plane => plane.ElementId == Front ? plane with { Pinned = false } : plane)] },
            "a plane not through the origin" => records with
            {
                Planes = [.. records.Planes.Select(plane => plane.ElementId == Across ? plane with { Origin = [0.5, 0, 0] } : plane)],
            },
            "a line that crosses its plane" => records.WithLine(Along, line => line with { End = [1, 0, 0] }),
            "a line not at the origin" => records.WithLine(Start, line => line with { Start = [0.2, 0, 0], End = [1, 0, 0] }),
            "a dimension of unknown flags" => records with
            {
                Dimensions = [.. records.Dimensions.Select(dimension => dimension.Id == 301 ? dimension with { Flags = 99 } : dimension)],
            },
            "an alignment not locked" => records with
            {
                Dimensions = [.. records.Dimensions.Select(dimension => dimension.Id == 302 ? dimension with { SegmentFlags = [FamilyRules.UnlockedSegmentFlag] } : dimension)],
            },
            // The line is not held in a plane of its own: only the other two lines are, which leaves it free to turn.
            "the measured line is not held" => records with
            {
                Lines = [.. records.Lines, new(Third, SketchOfStart, true, [0, 0, 0], [1, 0, 0])],
                Joints = [.. records.Joints, new(Start, 0, Third, 0)],
                Dimensions = [.. records.Dimensions.Where(dimension => dimension.Id != 301), SyntheticFamily.Alignment(303, 1, (Third, 0, -1), (Front, 0, -1))],
            },
            "no joint to the other line" => records with { Joints = [.. records.Joints.Where(joint => joint.LineId != Start)] },
            "a joint of the other ends" => records with { Joints = [.. records.Joints.Where(joint => joint.LineId != Start), new(Start, 1, Along, 1)] },
            // A centre plane stays in every type of a family, but the dimension that gives it a distance may be the one that moves it.
            "a centre plane a dimension moves" => records with
            {
                Planes = [.. records.Planes.Select(plane => plane.ElementId == Across ? plane with { Pinned = false, ReferenceName = 1 } : plane)],
                Dimensions = [.. records.Dimensions, SyntheticFamily.Linear(304, 0, 8, [(Across, 0, -1), (3, 0, -1)], [0], [700], [1.5])],
            },
            _ => records with
            {
                Dimensions = [.. records.Dimensions.Where(dimension => dimension.Id != 302), SyntheticFamily.Alignment(302, 0, (Along, 0, -1), (Across, 0, 1))],
            },
        });

        Assert.Null(LineSources(nested));
    }

    // The planes that hold the start of the line stay for good only where their places are proved: an anchor of the solver may be
    // provisional, and a model of the relations alone proves no place that a relation names.
    [Theory]
    [InlineData(false, false, false, true)]
    [InlineData(false, true, false, true)]
    [InlineData(true, false, false, true)]
    [InlineData(true, true, false, false)]
    [InlineData(false, true, true, false)]
    public void TheStartOfALineIsReleasedOnlyWhereItsPlanesAreProvedToStay(bool relationsOnly, bool named, bool provisional, bool released)
    {
        // A centre plane, which nothing but its name keeps.
        var nested = AtOrigin(records => records with
        {
            Planes = [.. records.Planes.Select(plane => plane.ElementId == Across ? plane with { Pinned = false, ReferenceName = 1 } : plane)],
        });
        foreach (bool ofSketch in new[] { false, true })
        {
            // The plane the sketch is drawn on is one of those that hold the start.
            var records = ofSketch ? nested with
            {
                Planes = [.. nested.Planes.Select(plane => plane.ElementId == Pin ? plane with { Pinned = false, DefinesOrigin = true } : plane)],
                SketchPlanes = new Dictionary<int, FamilySketchPlane> { [SketchOfStart] = new([0, 0, 1], new(Pin, -1, -1)) },
            } : nested;
            var (built, refusal) = FamilyModelBuilder.Build(records);
            Assert.True(refusal is null, refusal?.Detail);
            var place = ofSketch ? (Pin, 2) : (Across, 0);
            var places = built!.Places.Where(item => item.Key != place && item.Key != (Across, 0) && item.Key != (Pin, 2)).ToDictionary(item => item.Key, item => item.Value);
            int variable = built.Variables.Count;
            if (named) places[place] = variable;
            var model = built with
            {
                Variables = [.. built.Variables, new(0, true)], Places = places,
                Stays = provisional ? [.. built.Stays, new([variable], SyntheticFamily.Extrusion)] : built.Stays,
            };
            var (host, shape, _) = Setup([[Math.Cos(Turn), Math.Sin(Turn), 0], [-Math.Sin(Turn), Math.Cos(Turn), 0], [0, 0, 1]], Stood);
            shape = new NestedShape { Link = shape.Link, Model = model, Formulas = shape.Formulas, TypeValues = shape.TypeValues, RelationsOnly = relationsOnly };
            host = host with
            {
                Symbols = [host.Symbols![0] with
                {
                    Lines = new Dictionary<int, FamilyLocalLine> { [LineTag] = new([0, 0, 0], [1, 0, 0]) },
                    LineNumbers = new Dictionary<int, long> { [LineTag] = LineNumber },
                }],
            };
            var document = new NestedFamilyData(shape.Link, new FamilyData { Elements = [], Records = records }, shape.Formulas);
            var family = new FamilyData { Elements = [], Records = host, Nested = [document] };
            var holding = new FamilyModel([], [], [])
            {
                HeldPlanes = [new FamilyHeldPlane(Instance, [], "line") { Offsets = [new(LineTag, 0, 0, 0)] }],
            };

            var left = FamilyHeldPlaces.WithoutFixedOrigins(holding, family, new RvtFamilyTypes(0, [new("T", [])]), _ => shape);

            Assert.Equal(released ? 0 : 1, left.HeldPlanes.Count);
        }
    }

    // A loaded family that is not computed has no model to say what its relations move, but a plane that is pinned at its origin
    // is where it is whatever they hold: the hold of it moves nothing. Any other plane, and a family that is not read, keeps it.
    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    public void APlaneOfALoadedFamilyThatIsNotComputedIsReleasedOnlyWhereItIsPinned(bool pinned, bool read, bool released)
    {
        const long PlaneNumber = 3002;
        var nested = AtOrigin(records => records with
        {
            Planes = [.. records.Planes.Select(plane => plane.ElementId == Front ? plane with { Pinned = pinned } : plane)],
            Numbered = new Dictionary<long, int> { [PlaneNumber] = Front },
        });
        var (host, shape, _) = Setup(Stood, Stood);
        host = host with
        {
            Symbols = [host.Symbols![0] with { PlaneNumbers = new Dictionary<int, long> { [CentreFrontBack] = PlaneNumber } }],
        };
        var document = new NestedFamilyData(shape.Link, new FamilyData { Elements = [], Records = read ? nested : null }, shape.Formulas);
        var family = new FamilyData { Elements = [], Records = host, Nested = [document] };
        var holding = new FamilyModel([], [], []) { HeldPlanes = [Held(axis: 0)] };

        var left = FamilyHeldPlaces.WithoutFixedOrigins(holding, family, new RvtFamilyTypes(0, [new("T", [])]), _ => null);

        Assert.Equal(released ? 0 : 1, left.HeldPlanes.Count);
    }

    // A pinned plane stays where it is whatever names it, so a model of the relations alone proves it too, with or without a place
    // in the host; a computed loaded family gives the offsets itself (Calculate).
    [Theory]
    [InlineData(true, true, false, true)]
    [InlineData(true, true, true, true)]
    [InlineData(false, true, true, false)]
    [InlineData(true, false, true, false)]
    public void APinnedPlaneThatRelationsNameIsReleasedFromAFamilyThatIsNotComputed(bool pinned, bool relationsOnly, bool placed, bool released)
    {
        const long PlaneNumber = 3002;
        var nested = AtOrigin(records => records with
        {
            // A centre plane stays by its name, pinned or not.
            Planes = [.. records.Planes.Select(plane => plane.ElementId == Front ? plane with { Pinned = pinned, ReferenceName = 4 } : plane)],
            Numbered = new Dictionary<long, int> { [PlaneNumber] = Front },
        });
        var (host, shape, placement) = Setup(Stood, Stood);
        // The plane has a variable, as one that a relation names does.
        var places = shape.Model.Places.ToDictionary(item => item.Key, item => item.Value);
        places[(Front, 1)] = shape.Model.Variables.Count;
        var model = shape.Model with { Variables = [.. shape.Model.Variables, new(0, true)], Places = places };
        shape = new NestedShape { Link = shape.Link, Model = model, Formulas = shape.Formulas, TypeValues = shape.TypeValues, RelationsOnly = relationsOnly };
        host = host with
        {
            Symbols = [host.Symbols![0] with { PlaneNumbers = new Dictionary<int, long> { [CentreFrontBack] = PlaneNumber } }],
        };
        var document = new NestedFamilyData(shape.Link, new FamilyData { Elements = [], Records = nested }, shape.Formulas);
        var family = new FamilyData { Elements = [], Records = host, Nested = [document] };
        var holding = new FamilyModel([], [], []) { HeldPlanes = [Held(axis: 0)], Placements = placed ? [placement] : [] };

        var left = FamilyHeldPlaces.WithoutFixedOrigins(holding, family, new RvtFamilyTypes(0, [new("T", [])]), _ => shape);

        Assert.Equal(released ? 0 : 1, left.HeldPlanes.Count);
    }

    // An end of a line away from its origin is no place the loaded family is asked for: it stays held as saved.
    [Fact]
    public void AnEndOfALineIsNotTakenForTheWholeLine()
    {
        var (host, shape, placement) = Setup(Stood, Stood);
        var held = Held(axis: 0);

        Assert.NotNull(FamilyHeldPlaces.Sources(host, placement, held, shape, LoadedRecords()));
        Assert.Null(FamilyHeldPlaces.Sources(host, placement, held with { Offsets = [held.Offsets[0] with { End = 1 }] }, shape, LoadedRecords()));
    }

    // A plane the model gives no variable stays where it is only when every relation was read to say so.
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void APlaneThatTheRelationsAmongPlanesAloneDoNotPlaceIsNotFound(bool planesOnly, bool found)
    {
        var (host, shape, placement) = Setup(Stood, Stood);
        var model = shape.Model with
        {
            Places = shape.Model.Places.Where(item => item.Key != (CentreFrontBack, 1)).ToDictionary(item => item.Key, item => item.Value),
        };
        shape = new NestedShape { Link = shape.Link, Model = model, Formulas = shape.Formulas, TypeValues = shape.TypeValues, PlanesOnly = planesOnly };

        Assert.Equal(found, FamilyHeldPlaces.Sources(host, placement, Held(axis: 0), shape, LoadedRecords()) != null);
    }

    // A level stays where it is whether or not it is pinned, so the relations among the planes alone need not name it. A
    // reference plane none of them names is taken only where it is pinned, though its name keeps it in every type.
    [Theory]
    [InlineData("Level", 0, false, true)]
    [InlineData("RefPlane", 12, true, true)]
    [InlineData("RefPlane", 1, false, false)]
    public void APlaneNoRelationAmongPlanesNamesIsTakenOnlyWhereItCannotMove(string className, int name, bool pinned, bool taken)
    {
        const int Unnamed = 90, Tag = 20;
        const long Number = 3002;
        var nested = SyntheticFamily.Leaf();
        nested = nested with
        {
            Planes = [.. nested.Planes, new(Unnamed, className, name, [0, 0, 1], [0, 0, 1], Pinned: pinned)],
            Numbered = new Dictionary<long, int> { [Number] = Unnamed },
        };
        var (host, shape, placement) = Setup(Stood, Stood);
        host = host with
        {
            Symbols = [host.Symbols![0] with
            {
                Planes = new Dictionary<int, FamilyLocalPlane> { [Tag] = new([0, 0, 1], [0, 0, 1]) },
                PlaneNumbers = new Dictionary<int, long> { [Tag] = Number },
            }],
        };
        var (model, refusal) = FamilyModelBuilder.Build(nested);
        Assert.True(refusal is null, refusal?.Detail);
        shape = new NestedShape { Link = shape.Link, Model = model!, Formulas = shape.Formulas, TypeValues = shape.TypeValues, PlanesOnly = true };
        var held = new FamilyHeldPlane(Instance, [], $"plane {Tag} of instance {Instance} measured by 1") { Offsets = [new(Tag, 2, 0, 0)] };

        var sources = FamilyHeldPlaces.Sources(host, placement, held, shape, nested);

        Assert.Equal(taken, sources != null);
        if (sources == null) return;
        var source = Assert.Single(sources);
        Assert.Equal(1, source.Stored);
        Assert.Null(source.Variable);
    }

    private static FamilyRecords LoadedRecords() => SyntheticFamily.Leaf();

    private static FamilyHeldPlane Held(int axis) =>
        new(Instance, [], $"plane {CentreFrontBack} of instance {Instance} measured by 1") { Offsets = [new(CentreFrontBack, axis, 0, 0)] };

    private static (FamilyRecords Host, NestedShape Shape, FamilyPlacement Placement) Setup(double[][] stood, double[][] placed)
    {
        var host = SyntheticFamily.Leaf() with
        {
            Symbols = [new FamilySymbolRecord(SymbolId, Loaded, [], new Dictionary<int, FamilyLocalPlane>
            {
                [CentreFrontBack] = new([0, 0, 0], [0, 1, 0]),
            })],
            Instances = [new FamilyInstanceRecord(Instance, SymbolId, SymbolId, [0, 0, 0], stood, -1, Shown: true)],
        };
        var shape = new NestedShape
        {
            Link = new(Loaded, 1, 5, new Dictionary<long, long>()),
            Model = Assert.IsType<FamilyModel>(FamilyModelBuilder.Build(LoadedRecords()).Model),
            Formulas = new(null!, new WideBlockWalker.Walk(), new Dictionary<long, FamilyFormulas.Row>(), []),
            TypeValues = new Dictionary<long, double>(),
        };
        return (host, shape, new FamilyPlacement(Instance, SymbolId, SymbolId, [0, 0, 0], placed, null));
    }

    private static readonly double[][] Square = [[0, 1, 0], [1, 1, 0], [1, 1, 1], [0, 1, 1]];

    private static double[][] Shifted(double[][] corners, double x, double y, double z) => [.. corners.Select(c => new[] { c[0] + x, c[1] + y, c[2] + z })];

    // A face of a bend's end that the loaded family builds as another face than the one saved is the held face when its corners
    // across its normal are those saved, wherever it stands along that normal; it is then compared as it stands (not centred) to
    // say whether the clamps on it stay put.
    [Fact]
    public void FacesAreTheSameAcrossTheirNormalWhateverTheirPlaceAlongIt()
    {
        double[] normal = [0, 1, 0];

        Assert.True(FamilyHeldPlaces.SameCorners(Shifted(Square, 0, 2.5, 0), Square, normal, centred: false));
        // The outline moved across the normal is the same outline only when the faces are compared centred.
        Assert.False(FamilyHeldPlaces.SameCorners(Shifted(Square, 0.5, 0, 0), Square, normal, centred: false));
        Assert.True(FamilyHeldPlaces.SameCorners(Shifted(Square, 0.5, 2, -0.25), Square, normal, centred: true));
    }

    [Fact]
    public void ANotchMustStayOnTheSameBoundaryEdge()
    {
        double[] normal = [0, 1, 0], inset = [0.5, 1, 0.5];
        double[][] saved = [Square[0], inset, Square[1], Square[2], Square[3]];
        double[][] reversed = [Square[2], Square[1], inset, Square[0], Square[3]];
        double[][] movedNotch = [Square[0], Square[1], inset, Square[2], Square[3]];

        Assert.True(FamilyHeldPlaces.SameCorners(reversed, saved, normal, centred: false));
        Assert.False(FamilyHeldPlaces.SameCorners(movedNotch, saved, normal, centred: false));
        Assert.False(FamilyHeldPlaces.SameCorners(movedNotch, saved, normal, centred: true));
    }

    [Fact]
    public void HolesMayBeReorderedButMustStayInTheSamePlacesInTheOutline()
    {
        double[] normal = [0, 1, 0];
        double[][] one = [[0.1, 1, 0.1], [0.4, 1, 0.1], [0.4, 1, 0.4], [0.1, 1, 0.4]];
        double[][] two = Shifted(one, 0.5, 0, 0.5);
        IReadOnlyList<double[]>[] holes = [one, two];
        Assert.True(FamilyHeldPlaces.SameCorners(Square, Square, normal, centred: true,
            nowHoles: [two, [one[2], one[1], one[0], one[3]]], savedHoles: holes));
        Assert.False(FamilyHeldPlaces.SameCorners(Square, Square, normal, centred: true,
            nowHoles: [one, Shifted(two, 0.01, 0, 0)], savedHoles: holes));
        Assert.False(FamilyHeldPlaces.SameCorners(Square, Square, normal, centred: false, nowHoles: [one], savedHoles: holes));
    }

    [Fact]
    public void FacesOfAnotherOutlineOrCornerCountAreNotTheSame()
    {
        double[] normal = [0, 1, 0];
        double[][] wider = [[0, 1, 0], [2, 1, 0], [2, 1, 1], [0, 1, 1]];
        double[][] more = [.. Square, [0.5, 1, 1.5]];

        Assert.False(FamilyHeldPlaces.SameCorners(wider, Square, normal, centred: false));
        Assert.False(FamilyHeldPlaces.SameCorners(wider, Square, normal, centred: true));
        Assert.False(FamilyHeldPlaces.SameCorners(more, Square, normal, centred: false));
        // A corner twice does not stand for two corners: the corners are compared one for one in count, and both ways.
        Assert.False(FamilyHeldPlaces.SameCorners([.. Square, Square[0]], Square, normal, centred: false));
        Assert.False(FamilyHeldPlaces.SameCorners(Square, [Square[0], Square[0], Square[1], Square[2]], normal, centred: false));
        Assert.False(FamilyHeldPlaces.SameCorners([Square[0], Square[0], Square[1], Square[2]], Square, normal, centred: false));
        // A face with no corners is no face.
        Assert.False(FamilyHeldPlaces.SameCorners([], Square, normal, centred: true));
        Assert.False(FamilyHeldPlaces.SameCorners([], [], normal, centred: true));
        // One corner moved by more than the tolerance is another outline.
        Assert.False(FamilyHeldPlaces.SameCorners(Shifted(Square, 1e-6, 0, 0), Square, normal, centred: false));
        // The normal names the axis the corners are not compared along: along y here, so the same outline in x and z.
        Assert.True(FamilyHeldPlaces.SameCorners(Shifted(Square, 0, 1e-6, 0), Square, normal, centred: false));
    }
}
