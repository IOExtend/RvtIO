using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>A path of three curves in the plane XZ: a leg that leans (it starts the path), an arc and a leg up the Z axis. The sketch
/// holds the arc at its end on the upright leg by an angle and joins it to the leaning leg by a point only; a locked angle to the
/// level gives the leg its slope, a distance of the sketch its length, and two locked alignments to planes its free end. The radius
/// is shown and held by nothing. Nothing else may touch the legs and the arc: what moves any of them is refused.</summary>
public class FamilyFixedBendTests
{
    private const int Slant = 61, Upright = 62, Arc = 65, PlaneX = 9, PlaneZ = 10, Angle = 50, AlignX = 40, AlignZ = 41, Top = 42, Moved = 45;
    private const long Offset = 301;
    private const double Radius = 0.4, Run = 0.6, Rho = 0.1;
    private static readonly double Diagonal = Math.Sqrt(0.5);

    // The arc about (-Radius, 1) from its start on the leaning leg to its end on the line x = 0, a quarter of a quarter turn.
    private static readonly double[] Touch = [-Radius + Radius * Diagonal, 0, 1 - Radius * Diagonal], End = [0, 0, 1];
    private static readonly double[] Start = [Touch[0] - Run, 0, Touch[2] - Run];

    // The radius is shown by a dimension that holds nothing: no label, no lock.
    private static readonly FamilyRadialDimension Shown = new(92, new(Arc, 0, -1), -1, Radius, 12, FamilyRules.UnlockedSegmentFlag, false, 0);

    internal static FamilyRecords Records()
    {
        var round = SyntheticSweep.Round();
        var sweep = round.Sweeps![0];
        var arc = new FamilyArc([-Radius, 0, 1], [1, 0, 0], [0, 0, 1], Radius, -Math.PI / 4, 0);
        double length = Math.Sqrt(2) * Run;
        FamilyPlaneRecord[] planes =
        [
            new(PlaneX, "RefPlane", 12, [Start[0], 0, 0], [1, 0, 0], Pinned: true), new(PlaneZ, "RefPlane", 12, [0, 0, Start[2]], [0, 0, 1], Pinned: true),
        ];
        // The profile stands where the path goes on along the Z axis.
        double[] At(double[] point) => [End[0] + point[0] + 1, End[1] + point[1], End[2] + point[2]];
        return round with
        {
            Planes = [.. round.Planes.Select(plane => plane.ElementId is 80 or 81 or 82 ? plane : plane), .. planes],
            Lines =
            [
                new(Slant, 60, true, Start, Touch), new(Arc, 60, false, Touch, End, arc), new(Upright, 60, true, End, [0, 0, 2]),
                .. round.Lines.Where(line => line.SketchId == 70).Select(line => line with
                {
                    Start = At(line.Start), End = At(line.End), Arc = line.Arc is { } own ? own with { Center = At(own.Center) } : null,
                }),
            ],
            Joints = [new(Slant, 1, Arc, 0), new(Arc, 1, Upright, 0), .. round.Joints.Where(joint => joint.LineId < 0)],
            Constraints =
            [
                new(60, "VarSketchPPConstrObj"), new(60, "VarSketchPPConstrObj"), new(60, "VarSketchArcEndAngleConstrObj"),
                new(60, "VarSketchHorVerConstrObj", Upright), new(60, "VarSketchDistConstrObj", Slant, Distance: length),
                new(70, "VarSketchPPConstrObj"),
            ],
            ArcEndAngles = [new(60, Arc, 1)],
            Dimensions =
            [
                .. round.Dimensions.Where(dimension => dimension.Id is 84 or 86 or 24),
                SyntheticFamily.Alignment(AlignX, 0, (PlaneX, 0, -1), (Slant, 0, 0)), SyntheticFamily.Alignment(AlignZ, 2, (PlaneZ, 0, -1), (Slant, 0, 0)),
                // The upright leg stops at the top plane.
                SyntheticFamily.Alignment(Top, 2, (8, 0, -1), (Upright, 0, 1)),
            ],
            AngularDimensions = [new(Angle, [new(Slant, 0, -1), new(PlaneZ, 0, -1)], -1, Math.PI / 4, 12, FamilyRules.LockedSegmentFlag, false)],
            Referrers =
            [
                .. round.Referrers.Where(r => r.Field is not ("ProfileRefPlane.m_curveElemId" or "CurveElemDriver.EndInfo.m_elemId")),
                new(80, "ProfileRefPlane", "ProfileRefPlane.m_curveElemId", Upright),
                new(Slant, "CurveElem", "CurveElemDriver.EndInfo.m_elemId", Arc), new(Arc, "CurveElem", "CurveElemDriver.EndInfo.m_elemId", Upright),
                new(92, "RadialDim", "ArcRef.GeomRef.m_elemId", Arc),
                new(Top, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Upright),
                new(AlignX, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Slant), new(AlignZ, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Slant),
                new(Angle, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", Slant), new(Angle, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", PlaneZ),
            ],
            RadialDimensions = [round.RadialDimensions![0], Shown],
            Sweeps = [sweep with
            {
                Path = [new(Slant, false), new(Arc, false), new(Upright, false)], ProfileLine = Upright, ProfileOrigin = At([-1, 0, 0]),
                ProfilePlanes = [.. sweep.ProfilePlanes.Select(plane => plane with { Origin = At(plane.Origin) })],
                SideFaces = Enumerable.Range(0, 6).ToDictionary(i => 10 + i, i => new FamilySideFace(-1 - i / 3, new[] { Slant, Arc, Upright }[i % 3])),
            }],
        };
    }

    // The legs less the setbacks of the arc, and the arc as the facets it is cut into, times the area of the circle of the profile
    // cut into 720 facets: nothing of this reads the sweep.
    private static double Expected(double height)
    {
        double corner = Start[2] - Start[0], legs = Math.Sqrt(2) * -Start[0] + (height - corner);
        int divisions = FamilySweepBuilder.Divisions(Math.PI / 4);
        double section = 720 * 0.5 * Rho * Rho * Math.Sin(2 * Math.PI / 720);
        return section * (legs - 2 * Radius * Math.Tan(Math.PI / 8) + divisions * Math.Sin(Math.PI / 4 / divisions) * Radius);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(2.5)]
    [InlineData(3)]
    public void TheBendKeepsItsPlaceWhereTheUprightLegGrows(double height) =>
        Assert.Equal(Expected(height), SyntheticSweep.Volume(SyntheticSweep.Faces(Records(), 720, (SyntheticSweep.Width, 2), (SyntheticSweep.Height, height), (SyntheticSweep.Depth, 0.2))), 1e-9);

    private static void AssertRefused(FamilyRecords records, string detail) => SyntheticSweep.AssertRefused(records, "unsupported-construct", detail);

    // A radius that a label gives is no radius the sketch holds: the bend is then no one whose place the file keeps.
    [Fact]
    public void ALabelledRadiusIsRefused() =>
        AssertRefused(Records() with { RadialDimensions = [new(91, new(Arc, 0, -1), SyntheticSweep.Bend, Radius, 12, 0, false, 0)] }, $"curve {Arc}");

    [Fact]
    public void ARadiusThatALockedDimensionHoldsIsRefused() =>
        AssertRefused(Records() with { RadialDimensions = [new(91, new(Arc, 0, -1), -1, Radius, 12, FamilyRules.LockedSegmentFlag, false, 0)] }, $"curve {Arc}");

    [Fact]
    public void ASlopeThatALabelGivesIsRefused()
    {
        var records = Records();

        AssertRefused(records with { AngularDimensions = [.. records.AngularDimensions!.Select(angle => angle with { ParameterId = 12 })] }, $"curve {Arc}");
    }

    [Fact]
    public void ASlopeThatNothingLocksIsRefused()
    {
        var records = Records();

        AssertRefused(records with { AngularDimensions = [.. records.AngularDimensions!.Select(angle => angle with { SegmentFlags = FamilyRules.UnlockedSegmentFlag })] },
            $"curve {Arc}");
    }

    [Fact]
    public void ALengthThatIsNotTheOneTheLegHasIsRefused()
    {
        var records = Records();

        AssertRefused(records with
        {
            Constraints = [.. records.Constraints.Select(c => c.ClassName == "VarSketchDistConstrObj" ? c with { Distance = c.Distance + 0.1 } : c)],
        }, $"curve {Arc}");
    }

    [Fact]
    public void ASecondRelationOnTheLegIsRefused() =>
        AssertRefused(Records().Add(SyntheticFamily.Linear(Moved, 0, 12, [(1, 0, -1), (Slant, 0, 1)], [0], [-1], [0.5])), $"curve {Arc}");

    [Fact]
    public void ARelationOnTheArcIsRefused() =>
        AssertRefused(Records().Add(SyntheticFamily.Alignment(Moved, 0, (1, 0, -1), (Arc, 0, 1))), $"curve {Arc}");

    // A relation that names one element twice says nothing of another: the family is refused, not failed on.
    [Theory]
    [InlineData(AlignX)]
    [InlineData(AlignZ)]
    public void AnAlignmentOfTheLegToItselfIsRefused(int id)
    {
        var records = Records();

        AssertRefused(records with
        {
            Dimensions = [.. records.Dimensions.Select(dimension => dimension.Id == id
                ? dimension with { References = [new(Slant, 0, 0), new(Slant, 0, 0)] } : dimension)],
        }, $"curve {Arc}");
    }

    [Fact]
    public void AnAngleFromTheLegToItselfIsRefused()
    {
        var records = Records();

        AssertRefused(records with
        {
            AngularDimensions = [.. records.AngularDimensions!.Select(angle => angle with { References = [new(Slant, 0, -1), new(Slant, 0, -1)] })],
        }, $"curve {Arc}");
    }

    // The top plane stops the upright leg at the cap of the sweep, named by the edge of the leg that the cap ends (the file's history
    // of the sweep says which leg a tag runs along).
    private static FamilyRecords AtCapEdge(int sub, bool history = true)
    {
        var records = Records();
        var sweep = records.Sweeps![0];
        return records with
        {
            Dimensions = [.. records.Dimensions.Select(dimension => dimension.Id == Top
                ? dimension with { References = [dimension.References[0], new(sweep.Id, 14, sub)] } : dimension)],
            Sweeps = [sweep with { EdgeRuns = history ? new Dictionary<int, FamilyProfileCurve> { [14] = new(Upright, false) } : new Dictionary<int, FamilyProfileCurve>() }],
        };
    }

    [Theory]
    [InlineData(2)]
    [InlineData(2.5)]
    public void ThePlaneOfTheEndOfTheUprightLegHoldsItWhereTheCapEdgeEndsAtIt(double height) =>
        Assert.Equal(Expected(height), SyntheticSweep.Volume(SyntheticSweep.Faces(AtCapEdge(1), 720, (SyntheticSweep.Width, 2), (SyntheticSweep.Height, height), (SyntheticSweep.Depth, 0.2))), 1e-9);

    // Whether every relation of the model holds at the places the file stores, in the type the file was saved at.
    private static bool HoldsAsStored(FamilyRecords records)
    {
        var model = FamilyModelBuilder.Build(records).Model!;
        var saved = new Dictionary<long, double> { [SyntheticSweep.Width] = 2, [SyntheticSweep.Height] = 2, [SyntheticSweep.Depth] = 0.2 };
        return model.Equations.All(equation => Math.Abs(equation.Terms.Select((term, at) => FamilySolver.Coefficient(term, at, null)
            * model.Variables[term.Variable].Stored).Sum() - (equation.TargetIn(saved).Target ?? double.NaN)) <= 1e-6);
    }

    // Sub 1 of this edge is the end where the upright leg reaches the top plane; sub 0 is the other end,
    // the corner of its arc, which that plane does not hold in the type the file was saved at.
    [Fact]
    public void TheEndsOfACapEdgeAreTheEndsOfTheLegItRunsAlong()
    {
        Assert.True(HoldsAsStored(AtCapEdge(1)));
        Assert.False(HoldsAsStored(AtCapEdge(0)));
    }

    // Without the history the edge belongs to no leg.
    [Fact]
    public void AnEdgeOfNoKnownLegIsRefused() =>
        SyntheticSweep.AssertRefused(AtCapEdge(1, history: false), "unrecognized-reference", $"reference of {Top} to tag 14 of element {Records().Sweeps![0].Id}");

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void TheSameCapEdgeEndpointHoldsEitherPathTraversal(bool reversed, bool edgeReversed)
    {
        var records = SyntheticSweep.Pi();
        var sweep = records.Sweeps![0];
        records = records with
        {
            Dimensions = [.. records.Dimensions.Select(dimension => dimension.Id == 34
                ? dimension with { References = [dimension.References[0], new(sweep.Id, 14, edgeReversed ? 0 : 1)] } : dimension)],
            Sweeps = [sweep with
            {
                Path = reversed ? [.. sweep.Path.Reverse().Select(curve => curve with { Reversed = !curve.Reversed })] : sweep.Path,
                EdgeRuns = new Dictionary<int, FamilyProfileCurve> { [14] = new(63, edgeReversed) },
            }],
        };
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.True(refusal is null, $"{refusal?.Code}: {refusal?.Detail}");
        var solved = FamilySolver.Solve(model!, Type(0));
        Assert.Null(solved.Refusal);
    }

    // A plane a label moves moves the free end of the leg with it: the file's choice of what stays is not known.
    private static Dictionary<long, double> Type(double offset) => new()
    {
        [SyntheticSweep.Width] = 2, [SyntheticSweep.Height] = 2, [SyntheticSweep.Depth] = 0.2, [Offset] = offset,
    };

    [Fact]
    public void ATypeThatMovesTheFreeEndIsRefused()
    {
        var records = Records();
        // The plane of the end is the label from a plane that is held, and no longer held itself.
        var moved = records.Add(SyntheticFamily.Linear(Moved, 0, 8, [(11, 0, -1), (PlaneX, 0, -1)], [0], [Offset], [-Start[0]]))
            with { Planes = [.. records.Planes.Select(plane => plane.ElementId == PlaneX ? plane with { Pinned = false } : plane), new(11, "RefPlane", 12, [0, 0, 0], [1, 0, 0], Pinned: true)] };
        var (model, refusal) = FamilyModelBuilder.Build(moved);

        Assert.True(refusal is null, $"{refusal?.Code}: {refusal?.Detail}");
        Assert.Null(FamilySolver.Solve(model!, Type(-Start[0])).Refusal);
        Assert.NotNull(FamilySolver.Solve(model!, Type(-Start[0] + 0.1)).Refusal);
    }

    [Fact]
    public void TheBendIsBuilt()
    {
        var (model, refusal) = FamilyModelBuilder.Build(Records());

        Assert.True(refusal is null, $"{refusal?.Code}: {refusal?.Detail}");
        Assert.NotNull(model);
    }

    // A second sweep along the same path reads the bend the first one has read, and is no error.
    [Fact]
    public void TwoSweepsAlongOneFixedBendReadItOnce()
    {
        var (model, refusal) = FamilyModelBuilder.Build(FamilyPressBendTests.Twin(Records()));

        Assert.True(refusal is null, $"{refusal?.Code}: {refusal?.Detail}");
        Assert.Equal(2, model!.Sweeps.Count);
    }

    // The end of an edge at the corner of two straight legs is on the mitre, not where the leg ends.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void TheEndOfAnEdgeOnAMitreIsRefused(int sub)
    {
        var records = SyntheticSweep.Pi();
        var sweep = records.Sweeps![0];
        // The leg 62 runs along x from the plane 2 to the plane 3.
        var (model, refusal) = FamilyModelBuilder.Build(records with
        {
            Dimensions = [.. records.Dimensions, SyntheticFamily.Alignment(35, 0, (sub == 1 ? 3 : 2, 0, -1), (sweep.Id, 14, sub))],
            Sweeps = [sweep with { EdgeRuns = new Dictionary<int, FamilyProfileCurve> { [14] = new(62, false) } }],
        });

        Assert.Null(model);
        Assert.Equal("unrecognized-reference", refusal!.Code);
    }
}
