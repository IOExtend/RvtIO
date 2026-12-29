using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>The leg of a bend: a reference line from where two planes cross, as long as a label says and leaning by another
/// label from one of the planes, with a marker line square to it at its far end, and an instance of a loaded family held flush
/// with the line and the marker. The instance stands along the leg and turns with it (<see cref="FamilyLegTurn"/>).</summary>
public class FamilyElbowLegTests
{
    private const int Sketch = 90, Leg = 91, Marker = 92, Instance = 80, SymbolId = 81, Reach = 82, FlushLeg = 83, FlushMarker = 84;
    private const int LegLength = 85, Lean = 86, Followed = 87, Square = 88, CentreLeftRight = 1, CentreFrontBack = 4, LegTag = 4, MarkerTag = 47;
    private const long Length = 200, Angle = 201;

    // The leg stands up the second axis from the origin, 1.2 long, with the instance 0.7 deep standing 0.5 up it: the plane
    // of the instance on the leg is its second plane, the one at its far end the one across the leg 0.7 from its origin.
    private static readonly double[][] Stand = [[0, -1, 0], [1, 0, 0], [0, 0, 1]];

    internal static FamilyRecords Bend(Func<FamilyRecords, FamilyRecords>? change = null, double marker = 0.2)
    {
        var leaf = SyntheticFamily.Leaf();
        double reach = Math.Sqrt(2);
        var records = leaf with
        {
            Lines = [.. leaf.Lines, new(Leg, Sketch, true, [0, 0, 0], [0, 1.2, 0]), new(Marker, Sketch, true, [0, 1.2, 0], [marker, 1.2, 0])],
            Joints = [.. leaf.Joints, new(Leg, 1, Marker, 0)],
            Constraints =
            [
                .. leaf.Constraints, new(Sketch, "VarSketchPPConstrObj"), new(Sketch, "VarSketchDistConstrObj", Marker, Distance: marker),
            ],
            Dimensions =
            [
                .. leaf.Dimensions,
                SyntheticFamily.Alignment(Reach, 1, (CentreFrontBack, 0, -1), (Leg, 0, 0)),
                SyntheticFamily.Alignment(Reach + 100, 0, (CentreLeftRight, 0, -1), (Leg, 0, 0)),
                SyntheticFamily.Alignment(FlushLeg, 0, (Instance, LegTag, -1), (Leg, 0, -1)),
                SyntheticFamily.Alignment(FlushMarker, 1, (Instance, MarkerTag, -1), (Marker, 0, -1)),
                SyntheticFamily.Linear(LegLength, 1, 12, [(Leg, 0, 0), (Leg, 0, 1)], [0], [Length], [1.2]),
            ],
            AngularDimensions =
            [
                new(Lean, [new(CentreFrontBack, 0, -1), new(Leg, 0, -1)], Angle, Math.PI / 2, 12, FamilyRules.UnlockedSegmentFlag, false)
                    { Rays = [[reach, 0, 0], [0, reach, 0]] },
                new(Followed, [new(CentreFrontBack, 0, -1), new(Instance, LegTag, -1)], Angle, Math.PI / 2, 12, FamilyRules.UnlockedSegmentFlag, false)
                    { Rays = [[reach, 0, 0], [0, reach, 0]] },
                new(Square, [new(Leg, 0, -1), new(Marker, 0, -1)], -1, Math.PI / 2, 12, FamilyRules.LockedSegmentFlag, false),
            ],
            SketchPlanes = new Dictionary<int, FamilySketchPlane> { [Sketch] = new([0, 0, 1], new(7, -1, -1)) },
            Instances = [new(Instance, SymbolId, SymbolId, [0, 0.5, 0], Stand, -1, Shown: true)],
            Symbols =
            [
                new FamilySymbolRecord(SymbolId, 999, [], new Dictionary<int, FamilyLocalPlane>
                {
                    [LegTag] = new([0, 0, 0], [0, 1, 0]), [MarkerTag] = new([-0.7, 0, 0], [-1, 0, 0]),
                }),
            ],
            Referrers =
            [
                .. leaf.Referrers,
                new(Reach, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Leg), new(Reach + 100, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Leg),
                new(FlushLeg, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Leg), new(FlushMarker, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Marker),
                new(LegLength, "LinearDimString", "GeomSegInPlaneRef.GeomRef.m_elemId", Leg),
                new(Lean, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", Leg), new(Square, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", Leg),
                new(Square, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", Marker),
                new(Leg, "CurveElem", "CurveElemDriver.EndInfo.m_elemId", Marker),
                new(Sketch, "VarSketch", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", Leg),
                new(Sketch, "VarSketch", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", Marker),
            ],
        };
        return change == null ? records : change(records);
    }

    private static FamilyModel Built(FamilyRecords records)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.True(refusal is null, $"{refusal?.Code}: {refusal?.Detail}");
        return model!;
    }

    private static Dictionary<long, double> Type(double angle, double length = 1.2) =>
        new() { [Angle] = angle, [Length] = length, [100] = 3, [101] = 2 };

    // The instance stands at the length of the leg less its depth along the leg, which leans by the label from the plane it is
    // measured from to the side the angle was drawn on, and its axes turn with it.
    [Theory]
    [InlineData(Math.PI / 4, 1.2)]
    [InlineData(Math.PI / 2, 1.2)]
    [InlineData(2.2, 1.6)]
    public void TheInstanceStandsAlongTheLegAtTheLengthLessItsDepth(double angle, double length)
    {
        var model = Built(Bend());
        var placement = Assert.Single(model.Placements);
        var turn = Assert.IsType<FamilyLegTurn>(placement.Leg);
        var solution = FamilySolver.Solve(model, Type(angle, length));
        Assert.True(solution.Refusal is null, $"{solution.Refusal?.Code}: {solution.Refusal?.Detail}");

        double run = length - 0.7;
        Assert.Equal(run * Math.Cos(angle), solution.Positions![placement.Origin[0]], 9);
        Assert.Equal(run * Math.Sin(angle), solution.Positions[placement.Origin[1]], 9);
        Assert.Equal((0, 1, 1), (turn.Across, turn.Normal, turn.Factor));
    }

    [Fact]
    public void TheLeanIsTheSideTheStoredRaysShow()
    {
        // The angle drawn from the second plane's ray to the leg: rays towards -x and +y put the leg on the other side of the plane.
        var model = Built(Bend(records => records with
        {
            AngularDimensions = [.. records.AngularDimensions!.Select(angle => angle.Id is Lean or Followed
                ? angle with { Rays = [[-Math.Sqrt(2), 0, 0], [0, Math.Sqrt(2), 0]] } : angle)],
        }));
        var turn = Assert.IsType<FamilyLegTurn>(Assert.Single(model.Placements).Leg);
        var solution = FamilySolver.Solve(model, Type(Math.PI / 4));

        Assert.Equal(-1, turn.Factor);
        Assert.Equal(-0.5 * Math.Cos(Math.PI / 4), solution.Positions![Assert.Single(model.Placements).Origin[0]], 9);
    }

    // Anything the recognizer cannot prove leaves the sketch and the instance to the other rules, which refuse an instance
    // that a turned leg would move.
    public static TheoryData<string> Unproven => new()
    {
        "no right angle", "another label on the instance", "a marker that is not square", "a leg whose length no label gives",
        "an angle of the instance with no stored rays", "rays that are not the angle",
        "an angle of the instance drawn on the other side of the leg", "another instance standing on the instance",
        "a plane of the instance on the leg that lies flat", "a start aligned to itself", "an angle from the leg to itself",
    };

    [Theory]
    [MemberData(nameof(Unproven))]
    public void AnythingNotProvenIsNotTakenAsALeg(string what)
    {
        var records = Bend(r => what switch
        {
            "no right angle" => r with { AngularDimensions = [.. r.AngularDimensions!.Where(angle => angle.Id != Square)] },
            "another label on the instance" => r with
            {
                AngularDimensions = [.. r.AngularDimensions!.Select(angle => angle.Id == Followed ? angle with { ParameterId = Angle + 1 } : angle)],
            },
            "a marker that is not square" => r with
            {
                Lines = [.. r.Lines.Select(line => line.Id == Marker ? line with { End = [0.2, 1.4, 0] } : line)],
            },
            "a leg whose length no label gives" => r.Without(LegLength),
            "an angle of the instance with no stored rays" => r with
            {
                AngularDimensions = [.. r.AngularDimensions!.Select(angle => angle.Id == Lean ? angle with { Rays = null } : angle)],
            },
            "a plane of the instance on the leg that lies flat" => r with
            {
                Symbols = [new FamilySymbolRecord(SymbolId, 999, [], new Dictionary<int, FamilyLocalPlane>
                {
                    [LegTag] = new([0, 0, 0], [0, 0, 1]), [MarkerTag] = new([-0.7, 0, 0], [-1, 0, 0]),
                })],
            },
            "another instance standing on the instance" => r with
            {
                Instances = [.. r.Instances!, new(79, SymbolId, SymbolId, [0, 0.9, 0], Stand, -1, new FamilyReference(Instance, LegTag, -1), null, true)],
            },
            // A relation that names one element twice says nothing of another.
            "a start aligned to itself" => r with
            {
                Dimensions = [.. r.Dimensions.Select(dimension => dimension.Id == Reach
                    ? dimension with { References = [new(Leg, 0, 0), new(Leg, 0, 0)] } : dimension)],
            },
            "an angle from the leg to itself" => r with
            {
                AngularDimensions = [.. r.AngularDimensions!.Select(angle => angle.Id == Lean
                    ? angle with { References = [new(Leg, 0, -1), new(Leg, 0, -1)] } : angle)],
            },
            "an angle of the instance drawn on the other side of the leg" => r with
            {
                AngularDimensions = [.. r.AngularDimensions!.Select(angle => angle.Id == Followed
                    ? angle with { Rays = [[Math.Sqrt(2), 0, 0], [0, -Math.Sqrt(2), 0]] } : angle)],
            },
            _ => r with
            {
                AngularDimensions = [.. r.AngularDimensions!.Select(angle => angle.Id == Lean ? angle with { Rays = [[1, 0, 0], [1, 1, 0]] } : angle)],
            },
        });

        var (model, refusal) = FamilyModelBuilder.Build(records);

        Assert.True(model == null ? refusal != null : model.Placements.All(placement => placement.Leg == null));
    }

    // The angle of the instance may be drawn on the vertical angle of the leg's: both sides opposite, which turns alike.
    [Fact]
    public void TheVerticalAngleOfTheInstanceIsTheSameTurn()
    {
        var model = Built(Bend(records => records with
        {
            AngularDimensions = [.. records.AngularDimensions!.Select(angle => angle.Id == Followed
                ? angle with { Rays = [[-Math.Sqrt(2), 0, 0], [0, -Math.Sqrt(2), 0]] } : angle)],
        }));

        Assert.NotNull(Assert.Single(model.Placements).Leg);
    }

    // A leg turns by a label that is an angle between a plane and a line: nothing at zero or beyond a half turn.
    [Theory]
    [InlineData(0.0)]
    [InlineData(Math.PI)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    public void AnAngleThatLeavesNoLegIsRefused(double angle)
    {
        var turn = new FamilyLegTurn(Angle, Math.PI / 2, 0, 1, 1, Length, 0.7, 0, 0, 1, []);

        var (basis, refusal) = turn.Turned([[1, 0, 0], [0, 1, 0], [0, 0, 1]], Type(angle));

        Assert.Null(basis);
        Assert.Equal("inconsistent", refusal!.Code);
    }

    [Fact]
    public void ALegNoLongerThanTheInstanceIsDeepIsRefusedAndANumberTheTypeLacksIsAsked()
    {
        var turn = new FamilyLegTurn(Angle, Math.PI / 2, 0, 1, 1, Length, 0.7, 0, 0, 1, []);
        Basis(turn, Type(1, 0.7), "inconsistent");
        Basis(turn, Type(1, 0.5), "inconsistent");
        Basis(turn, new Dictionary<long, double> { [Length] = 1 }, "underdetermined");
        Basis(turn, new Dictionary<long, double> { [Angle] = 1 }, "underdetermined");
        // Where the loaded family calculates the numbers the type gives them: a run of any length above none, a plane on the leg.
        var calculated = turn with { RunParameterId = 300, OffLegParameterId = 301 };
        Basis(calculated, new() { [Angle] = 1, [300] = 0.1, [301] = 0 }, "");
        Basis(calculated, new() { [Angle] = 1, [300] = 0, [301] = 0 }, "inconsistent");
        Basis(calculated, new() { [Angle] = 1, [300] = 0.1, [301] = 0.01 }, "inconsistent");
        Basis(calculated, new() { [Angle] = 1, [300] = 0.1 }, "underdetermined");
    }

    private static void Basis(FamilyLegTurn turn, Dictionary<long, double> values, string code)
    {
        var (basis, refusal) = turn.Turned([[1, 0, 0], [0, 1, 0], [0, 0, 1]], values);
        Assert.Equal(code, refusal?.Code ?? "");
        Assert.Equal(code == "", basis != null);
    }

    // The instance turns about the axis square to the two the turn is in, by the change of the label, either way round.
    [Theory]
    [InlineData(1, Math.PI / 4)]
    [InlineData(-1, Math.PI / 4)]
    [InlineData(1, 2.0)]
    public void TheBasisTurnsByTheChangeOfTheLabel(int factor, double angle)
    {
        var turn = new FamilyLegTurn(Angle, Math.PI / 2, 0, 1, factor, Length, 0.7, 0, 0, 1, []);

        var (basis, refusal) = turn.Turned([[0, -1, 0], [1, 0, 0], [0, 0, 1]], Type(angle));

        Assert.Null(refusal);
        double by = factor * (angle - Math.PI / 2), cos = Math.Cos(by), sin = Math.Sin(by);
        double[][] expected = [[sin, -cos, 0], [cos, sin, 0], [0, 0, 1]];
        for (int row = 0; row < 3; row++)
            for (int axis = 0; axis < 3; axis++)
                Assert.Equal(expected[row][axis], basis![row][axis], 9);
    }
}
