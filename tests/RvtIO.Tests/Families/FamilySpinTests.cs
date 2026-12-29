using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>An instance on a work plane that a labelled angle to a reference line turns about its own origin (<see cref="FamilyAngleTurn"/>):
/// the line stays at a slope a locked angle gives it, two lines of a sketch of the family are copies (images) of lines of the instance
/// that cross at its origin, and lengths that only show a distance from where they start to planes say where the instance stands.</summary>
public class FamilySpinTests
{
    private const double Degree = Math.PI / 180;
    private const int Sketch = 90, Line = 91, ImageSketch = 93, ImageA = 94, ImageB = 95, Instance = 80, SymbolId = 81;
    private const int Slope = 96, Label = 97, ImageLabel = 98, Square = 99, AlignA = 100, AlignB = 101, OnX = 102, OnY = 103, Spare = 120;
    private const int PlaneTag = 10, LineATag = 11, LineBTag = 12, CentreLeftRight = 1, CentreFrontBack = 4, Level = 7, Loose = 9, Moved = 14;
    private const long Angle = 200, Shift = 201;

    private static readonly double[][] Upright = [[1, 0, 0], [0, 1, 0], [0, 0, 1]];

    private static double[] Unit(double degrees) => [Math.Cos(degrees * Degree), Math.Sin(degrees * Degree), 0];

    private static FamilyReferrer[] Referrers(int record, string className, params int[] targets) =>
        [.. targets.Select(target => new FamilyReferrer(record, className, "GeomSegInPlaneRef.GeomRef.m_elemId", target))];

    /// <summary>The line stands at 40 degrees to the first axis and a locked angle holds it at a slope to the centre plane across it. The
    /// first line of the instance lies <paramref name="alpha"/> degrees from the first axis of its symbol and the plane of the instance
    /// along it; the label is the angle of the file from the line to that plane (<paramref name="otherSide"/>: the other way round).
    /// The images are the two lines of the instance, which cross at its origin, and the starts of both are measured to the centre planes.</summary>
    internal static FamilyRecords Spinner(Func<FamilyRecords, FamilyRecords>? change = null, double[][]? basis = null,
        double alpha = 0, bool otherSide = false)
    {
        var leaf = SyntheticFamily.Leaf();
        basis ??= Upright;
        double[] a = [Math.Cos(alpha * Degree), Math.Sin(alpha * Degree), 0], b = [-Math.Sin(alpha * Degree), Math.Cos(alpha * Degree), 0];
        double[] aWorld = Stood(basis, a), bWorld = Stood(basis, b);
        double label = LabelOf(basis, b, otherSide);
        var records = leaf with
        {
            Lines =
            [
                .. leaf.Lines, new(Line, Sketch, true, [0, 0, 0], Unit(40)),
                new(ImageA, ImageSketch, true, [0, 0, 0], aWorld), new(ImageB, ImageSketch, true, [0, 0, 0], bWorld),
            ],
            Joints = [.. leaf.Joints, new(ImageA, 0, ImageB, 0)],
            Constraints = [.. leaf.Constraints, new(Sketch, "VarSketchPPConstrObj"), new(ImageSketch, "VarSketchPPConstrObj")],
            Dimensions =
            [
                .. leaf.Dimensions,
                SyntheticFamily.Alignment(AlignA, 1, (ImageA, 0, -1), (Instance, LineATag, -1)),
                SyntheticFamily.Alignment(AlignB, 0, (ImageB, 0, -1), (Instance, LineBTag, -1)),
                SyntheticFamily.Linear(OnX, 0, 12, [(ImageA, 0, 0), (CentreLeftRight, 0, -1)], [FamilyRules.UnlockedSegmentFlag], [-1], [0]),
                SyntheticFamily.Linear(OnY, 1, 12, [(ImageA, 0, 0), (CentreFrontBack, 0, -1)], [FamilyRules.UnlockedSegmentFlag], [-1], [0]),
            ],
            AngularDimensions =
            [
                new(Slope, [new(Line, 0, -1), new(CentreLeftRight, 0, -1)], -1, 50 * Degree, 12, FamilyRules.LockedSegmentFlag, false),
                new(Label, [new(Instance, PlaneTag, -1), new(Line, 0, -1)], Angle, label, 12, FamilyRules.UnlockedSegmentFlag, false),
                new(ImageLabel, [new(Line, 0, -1), new(ImageA, 0, -1)], Angle, label, 12, FamilyRules.UnlockedSegmentFlag, false),
                new(Square, [new(ImageA, 0, -1), new(ImageB, 0, -1)], -1, 90 * Degree, 12, FamilyRules.LockedSegmentFlag, false),
            ],
            SketchPlanes = new Dictionary<int, FamilySketchPlane>
            {
                [Sketch] = new([0, 0, 1], new(Level, -1, -1)), [ImageSketch] = new([0, 0, 1], new(Level, -1, -1)),
            },
            Instances = [new(Instance, SymbolId, SymbolId, [0, 0, 0], basis, Level, new FamilyReference(Level, -1, -1), [0, 0, 1], true)],
            Symbols =
            [
                new FamilySymbolRecord(SymbolId, 999, [], new Dictionary<int, FamilyLocalPlane> { [PlaneTag] = new([0, 0, 0], b) })
                {
                    Lines = new Dictionary<int, FamilyLocalLine>
                    {
                        [LineATag] = new([0, 0, 0], a, 0, 1), [LineBTag] = new([0, 0, 0], b, 0, 1),
                    },
                },
            ],
            Referrers =
            [
                .. leaf.Referrers,
                .. Referrers(AlignA, "Alignment", ImageA), .. Referrers(AlignB, "Alignment", ImageB),
                .. Referrers(OnX, "LinearDimString", ImageA, CentreLeftRight), .. Referrers(OnY, "LinearDimString", ImageA, CentreFrontBack),
                .. Referrers(Slope, "AngularDim", Line, CentreLeftRight), .. Referrers(Label, "AngularDim", Instance, Line),
                .. Referrers(ImageLabel, "AngularDim", Line, ImageA), .. Referrers(Square, "AngularDim", ImageA, ImageB),
                new(ImageA, "CurveElem", "CurveElemDriver.EndInfo.m_elemId", ImageB),
                new(Sketch, "VarSketch", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", Line),
                new(ImageSketch, "VarSketch", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", ImageA),
                new(ImageSketch, "VarSketch", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", ImageB),
            ],
        };
        return change == null ? records : change(records);
    }

    // A vector of the symbol as the stand turns it into the frame of the family.
    private static double[] Stood(double[][] basis, double[] vector) =>
        [.. Enumerable.Range(0, 3).Select(row => Enumerable.Range(0, 3).Sum(column => vector[column] * basis[column][row]))];

    // The angle the file draws from the line to the plane whose normal is given, and the label it carries: that angle or its
    // negative, whichever the label of the file is read to be on the side the angle was drawn on.
    private static double LabelOf(double[][] basis, double[] normal, bool otherSide)
    {
        double[] world = Stood(basis, normal);
        double drawn = Math.Atan2(world[0], -world[1]) - 40 * Degree, side = otherSide ? -1 : 1;
        return (side * drawn % Math.PI + Math.PI) % Math.PI;
    }

    private static FamilyModel Built(FamilyRecords records)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.True(refusal is null, $"{refusal?.Code}: {refusal?.Detail}");
        return model!;
    }

    // The angle from the line to the plane of the instance, as the file draws it, in a basis.
    private static double Drawn(double[][] basis, double[] normal)
    {
        double[] world = Stood(basis, normal);
        return Math.Atan2(world[0], -world[1]) - 40 * Degree;
    }

    private static bool Alike(double a, double b)
    {
        double apart = Math.Abs(a - b) % Math.PI;
        return Math.Min(apart, Math.PI - apart) <= 1e-9;
    }

    [Fact]
    public void ALabelledAngleToALineTurnsTheInstanceAboutItsOrigin()
    {
        var model = Built(Spinner());

        var spin = Assert.Single(model.Placements).Spin!;
        Assert.Equal((Angle, 140 * Degree, 0, 1, 1), (spin.ParameterId, spin.Stored, spin.Across, spin.Normal, spin.Factor));
    }

    // The label is the angle between the plane of the instance and the line, whatever way the stand lays the plane: the turned
    // plane makes that angle with the line, on the side the file draws it, in every type that gives a label within a quarter turn.
    [Theory]
    [InlineData(false, false, 63.0, 20.0)]
    [InlineData(false, false, 63.0, -10.0)]
    [InlineData(false, true, 63.0, 20.0)]
    [InlineData(true, false, 63.0, 10.0)]
    [InlineData(true, true, 63.0, 10.0)]
    [InlineData(true, true, 63.0, -1.0)]
    public void TheTurnedPlaneMakesTheLabelWithTheLine(bool mirrored, bool otherSide, double alpha, double change)
    {
        // A mirror of the second axis puts the plane on the other side of the line.
        double[][] stand = mirrored ? [[1, 0, 0], [0, -1, 0], [0, 0, 1]] : Upright;
        double[] normal = [-Math.Sin(alpha * Degree), Math.Cos(alpha * Degree), 0];
        double stored = LabelOf(stand, normal, otherSide), side = otherSide ? -1 : 1;
        var spin = Assert.Single(Built(Spinner(basis: stand, alpha: alpha, otherSide: otherSide)).Placements).Spin!;
        double label = stored + change * Degree;

        var (basis, refusal) = spin.Turned(stand, new Dictionary<long, double> { [Angle] = label });

        Assert.Null(refusal);
        Assert.Equal(side, spin.Factor);
        Assert.True(Alike(Drawn(basis!, normal), side * label), $"{Drawn(basis!, normal) / Degree} against {side * label / Degree}");
    }

    // Each of these leaves the instance to the other rules, which refuse what would be moved by a turn nothing says.
    public static TheoryData<string> NotASpin => new()
    {
        "a label that is no angle of the drawing", "an angle that names the instance twice", "a line with no slope",
        "a slope that is not locked", "another instance on the line", "a line apart in the sketch of the images",
        "an image no alignment holds", "an image that another length holds", "an image with an angle of its own",
        "an image with an angle of its own that no referrer lists",
        "an image not square to the other", "a plane of the instance that lies flat",
    };

    [Theory]
    [MemberData(nameof(NotASpin))]
    public void AnythingNotProvenIsNotASpin(string what)
    {
        var records = Spinner(r => what switch
        {
            "a label that is no angle of the drawing" => r with
            {
                AngularDimensions = [.. r.AngularDimensions!.Select(angle => angle.Id == Label ? angle with { Value = 100 * Degree } : angle)],
            },
            "an angle that names the instance twice" => r with
            {
                AngularDimensions = [.. r.AngularDimensions!,
                    new(Spare, [new(Instance, PlaneTag, -1), new(CentreFrontBack, 0, -1)], Shift, 30 * Degree, 12, FamilyRules.UnlockedSegmentFlag, false)],
                Referrers = [.. r.Referrers, .. Referrers(Spare, "AngularDim", Instance, CentreFrontBack)],
            },
            "a line with no slope" => r with { AngularDimensions = [.. r.AngularDimensions!.Where(angle => angle.Id != Slope)] },
            "a slope that is not locked" => r with
            {
                AngularDimensions = [.. r.AngularDimensions!.Select(angle => angle.Id == Slope ? angle with { SegmentFlags = FamilyRules.UnlockedSegmentFlag } : angle)],
            },
            "another instance on the line" => r with
            {
                Instances = [.. r.Instances!, new(82, SymbolId, SymbolId, [0, 0, 0], Upright, Level, new FamilyReference(Level, -1, -1), [0, 0, 1], true)],
                AngularDimensions = [.. r.AngularDimensions!, new(Spare, [new(82, PlaneTag, -1), new(Line, 0, -1)], Shift, 140 * Degree, 12, FamilyRules.UnlockedSegmentFlag, false)],
                Referrers = [.. r.Referrers, .. Referrers(Spare, "AngularDim", 82, Line)],
            },
            "a line apart in the sketch of the images" => r with { Lines = [.. r.Lines, new(96, ImageSketch, true, [0, 2, 0], [1, 2, 0])] },
            "an image no alignment holds" => r.Without(AlignB),
            "an image that another length holds" => r.Add(SyntheticFamily.Linear(Spare, 1, 12, [(ImageB, 0, 1), (CentreFrontBack, 0, -1)], [1], [-1], [1])),
            "an image with an angle of its own" => r with
            {
                AngularDimensions = [.. r.AngularDimensions!, new(Spare, [new(ImageB, 0, -1), new(CentreFrontBack, 0, -1)], Shift, 30 * Degree, 12, FamilyRules.UnlockedSegmentFlag, false)],
                Referrers = [.. r.Referrers, .. Referrers(Spare, "AngularDim", ImageB, CentreFrontBack)],
            },
            "an image with an angle of its own that no referrer lists" => r with
            {
                AngularDimensions = [.. r.AngularDimensions!, new(Spare, [new(ImageB, 0, -1), new(CentreFrontBack, 0, -1)], Shift, 30 * Degree, 12, FamilyRules.UnlockedSegmentFlag, false)],
            },
            "an image not square to the other" => r with
            {
                AngularDimensions = [.. r.AngularDimensions!.Where(angle => angle.Id != Square)],
            },
            _ => r with
            {
                Symbols = [new FamilySymbolRecord(SymbolId, 999, [], new Dictionary<int, FamilyLocalPlane> { [PlaneTag] = new([0, 0, 0], [0, 0, 1]) })
                {
                    Lines = r.Symbols![0].Lines,
                }],
            },
        });

        var (model, refusal) = FamilyModelBuilder.Build(records);

        Assert.True(model == null ? refusal != null : model.Placements.All(placement => placement.Spin == null));
    }

    // The two lengths only show a distance: they place the origin where nothing else does, and give way to what does.
    [Fact]
    public void LengthsThatOnlyShowADistanceHoldOnlyWhatTheOthersLeaveFree()
    {
        var model = Built(Spinner());

        var equations = model.Equations.Where(equation => equation.SourceElementId is OnX or OnY).ToList();
        Assert.Equal(2, equations.Count);
        Assert.All(equations, equation => Assert.True(equation.IsWeak));
    }

    // A length from a plane at the origin to the start of a line of the instance holds the instance at that length from the plane:
    // the plane the length of the image names is only shown, and stays where it is.
    [Fact]
    public void ALengthThatOnlyShowsYieldsToOneThatHoldsTheOrigin()
    {
        var model = Built(Spinner(r => r with
        {
            Planes = [.. r.Planes, new(Loose, "RefPlane", 12, [0, 0, 0], [1, 0, 0])],
            Dimensions =
            [
                .. r.Dimensions.Select(d => d.Id == OnX ? d with { References = [new(ImageA, 0, 0), new(Loose, 0, -1)] } : d),
                // The start of a line of the instance is held at a length of the centre plane that a label gives, and the plane the
                // image is measured to is held on the centre plane.
                SyntheticFamily.Linear(Spare, 0, 12, [(CentreLeftRight, 0, -1), (Instance, LineATag, 0)], [FamilyRules.LockedSegmentFlag], [Shift], [0]),
                SyntheticFamily.Linear(Spare + 1, 0, 12, [(CentreLeftRight, 0, -1), (Loose, 0, -1)], [FamilyRules.LockedSegmentFlag], [-1], [0]),
            ],
        }));
        var placement = Assert.Single(model.Placements);

        var solution = FamilySolver.Solve(model, new Dictionary<long, double> { [Angle] = 140 * Degree, [Shift] = 0.3, [100] = 3, [101] = 2 });

        Assert.True(solution.Refusal is null, $"{solution.Refusal?.Code}: {solution.Refusal?.Detail}");
        Assert.Equal(0.3, solution.Positions![placement.Origin[0]], 9);
        Assert.Equal(0, solution.Positions[model.Places[(Loose, 0)]], 9);
    }

    // Two lines through the origin that are one line say nothing of where their common start is.
    [Fact]
    public void ImagesOfOneLineDoNotPlaceTheOrigin()
    {
        var model = Built(Spinner(r => r with
        {
            Lines = [.. r.Lines.Select(line => line.Id == ImageB ? line with { End = [2, 0, 0] } : line)],
            Symbols = [r.Symbols![0] with
            {
                Lines = new Dictionary<int, FamilyLocalLine>
                {
                    [LineATag] = new([0, 0, 0], [1, 0, 0], 0, 1), [LineBTag] = new([0, 0, 0], [-1, 0, 0], 0, 1),
                },
            }],
            AngularDimensions = [.. r.AngularDimensions!.Where(angle => angle.Id != Square),
                new(Spare, [new(Line, 0, -1), new(ImageB, 0, -1)], Angle, 140 * Degree, 12, FamilyRules.UnlockedSegmentFlag, false)],
            Referrers = [.. r.Referrers.Where(referrer => referrer.RecordId != Square), .. Referrers(Spare, "AngularDim", Line, ImageB)],
        }));

        Assert.NotNull(Assert.Single(model.Placements).Spin);
        Assert.DoesNotContain(model.Equations, equation => equation.SourceElementId is OnX or OnY);
    }

    // A length between the starts of the images is the start's distance from itself and says nothing of a plane.
    [Fact]
    public void ALengthBetweenTwoStartsOfImagesIsNoCrash()
    {
        var model = Built(Spinner(r => r.Add(SyntheticFamily.Linear(Spare, 0, 12, [(ImageA, 0, 0), (ImageB, 0, 0)],
            [FamilyRules.UnlockedSegmentFlag], [-1], [0]))));

        Assert.NotNull(Assert.Single(model.Placements).Spin);
    }

    // A turn moves an end of a line of the instance that is not at its origin, except along the axis it turns about.
    [Fact]
    public void AnEndOfALineOfATurnedInstanceMeasuredAcrossTheTurnIsRefused()
    {
        FamilyRecords Measured(double[] direction) => Spinner(r => r with
        {
            Symbols = [r.Symbols![0] with
            {
                Lines = new Dictionary<int, FamilyLocalLine>(r.Symbols[0].Lines) { [13] = new([0, 0, 0], direction, 0, 0.5) },
            }],
        }).Add(SyntheticFamily.Linear(Spare, 0, 12, [(CentreLeftRight, 0, -1), (Instance, 13, 1)], [FamilyRules.LockedSegmentFlag], [-1], [0]));

        // The end stands on the plane across the first axis the turn is in, and the turn takes it off.
        var (model, refusal) = FamilyModelBuilder.Build(Measured([0, 1, 0]));

        Assert.Null(model);
        Assert.Equal("unsupported-construct", refusal!.Code);
    }

    // An end of a line at the origin stays where the turn leaves the instance.
    [Fact]
    public void TheStartOfALineAtTheOriginOfATurnedInstanceCanBeMeasured()
    {
        var model = Built(Spinner(r => r.Add(SyntheticFamily.Linear(Spare, 0, 12, [(CentreLeftRight, 0, -1), (Instance, LineATag, 0)],
            [FamilyRules.LockedSegmentFlag], [-1], [0]))));

        Assert.NotNull(Assert.Single(model.Placements).Spin);
    }

    // The angle to a reference plane across the axis the instance turns about, as to a line: the plane is a line in the plane of the
    // turn, which stays where it is as long as no other angle names it.
    private static FamilyRecords ToPlane(FamilyRecords records, int plane, params FamilyAngularDimension[] others) => records with
    {
        AngularDimensions =
        [
            new(Label, [new(Instance, PlaneTag, -1), new(plane, 0, -1)], Angle, 30 * Degree, 12, FamilyRules.UnlockedSegmentFlag, false),
            .. others,
        ],
        Referrers = [.. records.Referrers.Where(r => r.RecordId is not (Label or Slope or ImageLabel or Square)), .. Referrers(Label, "AngularDim", Instance, plane),
            .. others.SelectMany(angle => angle.References.Select(reference => new FamilyReferrer(angle.Id, "AngularDim",
                "GeomSegInPlaneRef.GeomRef.m_elemId", reference.ElementId)))],
    };

    // No copy of its lines stands in the sketch of the family: the instance is turned by the label alone.
    private static FamilyRecords Alone(FamilyRecords records) => records.Without(AlignA).Without(AlignB).Without(OnX).Without(OnY);

    [Fact]
    public void ALabelledAngleToAReferencePlaneTurnsTheInstanceAboutItsOrigin()
    {
        var spin = Assert.Single(Built(ToPlane(Alone(Spinner(alpha: 30)), CentreFrontBack)).Placements).Spin!;

        Assert.Equal((Angle, 30 * Degree, 0, 1, 1), (spin.ParameterId, spin.Stored, spin.Across, spin.Normal, spin.Factor));
    }

    // An angle has no first and second side: the plane written before the instance turns it the same way.
    [Fact]
    public void ALabelledAngleToAReferencePlaneIsTheSameWhicheverReferenceComesFirst()
    {
        var records = ToPlane(Alone(Spinner(alpha: 30)), CentreFrontBack);
        var reversed = records with { AngularDimensions = [records.AngularDimensions![0] with { References = [.. records.AngularDimensions[0].References.Reverse()] }] };

        Assert.Equal(Assert.Single(Built(records).Placements).Spin, Assert.Single(Built(reversed).Placements).Spin);
    }

    [Fact]
    public void AnAngleToAReferencePlaneThatAnotherAngleNamesOrThatLiesAlongTheAxisIsNoSpin()
    {
        var named = ToPlane(Alone(Spinner(alpha: 30)), CentreFrontBack,
            new FamilyAngularDimension(Spare, [new(CentreFrontBack, 0, -1), new(Line, 0, -1)], Shift, 30 * Degree, 12, FamilyRules.UnlockedSegmentFlag, false));
        var along = ToPlane(Alone(Spinner(alpha: 30)), Level);

        foreach (var records in new[] { named, along })
        {
            var (model, refusal) = FamilyModelBuilder.Build(records);
            Assert.True(model == null ? refusal != null : model.Placements.All(placement => placement.Spin == null));
        }
    }

    // A reference line of the symbol along the axis the instance turns about, through its origin, stays where the origin is whatever
    // the turn; a line beside it or across it moves with the turn and is refused.
    private static FamilyRecords MeasuredLine(double[] origin, double[] direction) => Spinner(r => r with
    {
        Symbols = [r.Symbols![0] with
        {
            Lines = new Dictionary<int, FamilyLocalLine>(r.Symbols[0].Lines) { [13] = new(origin, direction, 0, 0.5) },
        }],
    }).Add(SyntheticFamily.Linear(Spare, 0, 12, [(CentreLeftRight, 0, -1), (Instance, 13, -1)], [FamilyRules.LockedSegmentFlag], [-1], [0]));

    [Fact]
    public void ALineAlongTheTurnAxisThroughTheOriginCanBeMeasuredAcrossIt()
    {
        var model = Built(MeasuredLine([0, 0, 0], [0, 0, 1]));

        Assert.NotNull(Assert.Single(model.Placements).Spin);
    }

    [Theory]
    [InlineData(1.0, 0.0, 0.0, 0.0, 0.0, 1.0)]
    [InlineData(0.0, 0.0, 0.0, 0.0, 1.0, 0.0)]
    [InlineData(0.0, 0.0, 0.0, 1.0, 0.0, 1.0)]
    public void ALineBesideTheTurnAxisOrNotAlongItIsRefusedAcrossIt(double ox, double oy, double oz, double dx, double dy, double dz)
    {
        var (model, refusal) = FamilyModelBuilder.Build(MeasuredLine([ox, oy, oz], [dx, dy, dz]));

        Assert.Null(model);
        Assert.Equal("unsupported-construct", refusal!.Code);
    }
}
