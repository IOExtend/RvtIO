using RvtIO.Families;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>A revolution about an axis that leans in the plane of its sketch: made-up families that meet each condition of the
/// rule and mean something else.</summary>
public class FamilyLeaningAxisTests
{
    private const long Radius = 100, Height = 101;

    /// <summary>The cylinder of <see cref="SyntheticRevolution.Cylinder"/> turned about an axis that starts at its corner at the
    /// origin and leans to the left by <paramref name="lean"/> (the run along X per unit of height), the start of the axis held to
    /// the centre plane and the level.</summary>
    internal static FamilyRecords Leaning(double lean, bool holdStart = true)
    {
        var cylinder = SyntheticRevolution.Cylinder();
        return cylinder with
        {
            Lines = [.. cylinder.Lines.Select(line => line.Id == SyntheticRevolution.AxisLine ? line with { End = [-2 * lean, 0, 2] } : line)],
            Dimensions =
            [
                .. cylinder.Dimensions.Where(dimension => dimension.Id != 31),
                .. holdStart
                    ? new[]
                    {
                        SyntheticFamily.Alignment(31, 0, (1, 0, -1), (SyntheticRevolution.AxisLine, 0, 0)),
                        SyntheticFamily.Alignment(36, 2, (4, 0, -1), (SyntheticRevolution.AxisLine, 0, 0)),
                    }
                    : [],
            ],
        };
    }

    private const long Offset = 105;

    /// <summary>The leaning cylinder whose axis starts on a plane at X = -1 that the parameter <c>Offset</c> places left of the
    /// centre plane.</summary>
    internal static FamilyRecords OnMovingPlane()
    {
        var records = Leaning(0.3);
        return records with
        {
            Lines = [.. records.Lines.Select(line => line.Id == SyntheticRevolution.AxisLine ? line with { Start = [-1, 0, 0], End = [-1.6, 0, 2] } : line)],
            Planes = [.. records.Planes, new(7, "RefPlane", 16, [-1, 0, 0], [1, 0, 0])],
            Dimensions =
            [
                .. records.Dimensions.Where(dimension => dimension.Id != 31),
                SyntheticFamily.Alignment(31, 0, (7, 0, -1), (SyntheticRevolution.AxisLine, 0, 0)),
                SyntheticFamily.Linear(40, 0, 8, [(7, 0, -1), (1, 0, -1)], [0], [Offset], [1]),
            ],
        };
    }

    /// <summary>The axis of <see cref="OnMovingPlane"/> whose end is placed too: along X by a plane that a locked dimension keeps 0.6
    /// from the plane of the start, along Z by the plane of the height.</summary>
    private static FamilyRecords WithEndPlaced()
    {
        var records = OnMovingPlane();
        return records with
        {
            Planes = [.. records.Planes, new(8, "RefPlane", 16, [-1.6, 0, 0], [1, 0, 0])],
            Dimensions =
            [
                .. records.Dimensions,
                SyntheticFamily.Linear(41, 0, 8, [(7, 0, -1), (8, 0, -1)], [FamilyRules.LockedSegmentFlag], [-1], [0.6]),
                SyntheticFamily.Alignment(37, 0, (8, 0, -1), (SyntheticRevolution.AxisLine, 0, 1)),
                SyntheticFamily.Alignment(38, 2, (5, 0, -1), (SyntheticRevolution.AxisLine, 0, 1)),
            ],
        };
    }

    private static FamilySolution Solve(FamilyRecords records, double offset, double height = 2)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.True(model != null, refusal?.Code + " " + refusal?.Detail);
        return FamilySolver.Solve(model!, new Dictionary<long, double> { [Radius] = 1, [Height] = height, [Offset] = offset });
    }

    // Nothing but its slope ties the end of the axis to the start: a type that moves the start must not carry the end along, where
    // the line may turn instead, so it is refused; the saved type is not.
    [Fact]
    public void AFreeEndOfALeaningAxisStaysWhereItIsDrawnAndATypeThatMovesTheStartIsRefused()
    {
        Assert.Null(Solve(OnMovingPlane(), 1).Refusal);

        Assert.Equal("inconsistent", Solve(OnMovingPlane(), 2).Refusal?.Code);
    }

    // Where relations place both ends the line moves as they say, as long as its slope holds.
    [Fact]
    public void ALeaningAxisWhoseEndsTheRelationsPlaceFollowsThemWhereTheSlopeHolds()
    {
        var model = FamilyModelBuilder.Build(WithEndPlaced()).Model!;
        var moved = FamilySolver.Solve(model, new Dictionary<long, double> { [Radius] = 1, [Height] = 2, [Offset] = 2 });

        Assert.Null(moved.Refusal);
        Assert.Equal(-2, moved.Positions![Assert.Single(model.Revolutions).AxisPosition], 1e-12);
        // A taller type puts the end further up and leaves the slope behind.
        Assert.Equal("inconsistent", Solve(WithEndPlaced(), 1, height: 3).Refusal?.Code);
    }

    /// <summary>The domed profile of <see cref="SyntheticRevolution.Domed"/> turned about the origin by <paramref name="lean"/>, as
    /// a leaning revolution: every corner and the centre of the arc stand where the turn puts them.</summary>
    private static (FamilyRevolution Revolution, double[] Positions, double[] Upright, FamilyRevolution Straight) DomedLeaning(double lean)
    {
        var straight = Assert.Single(SyntheticRevolution.Domed().Revolutions);
        double[] upright = [.. SyntheticRevolution.Domed().Variables.Select(variable => variable.Stored)];
        var positions = new List<double> { upright[0], 0, 0 };
        (double X, double Z) Turned(double x, double z) => (x * Math.Cos(lean) + z * Math.Sin(lean), -x * Math.Sin(lean) + z * Math.Cos(lean));
        var corners = straight.Loops[0].Select(corner =>
        {
            var (x, z) = Turned(upright[corner.X], upright[corner.Z]);
            positions.AddRange([x, z]);
            return new FamilyVertex(positions.Count - 2, corner.Y, positions.Count - 1);
        }).ToList();
        var arcs = straight.Arcs![0].Select(arc =>
        {
            if (arc is not { } segment) return (FamilyArcSegment?)null;
            // The centre is given along Z first, then along X (the axes that follow the normal Y).
            var (x, z) = Turned(upright[segment.CenterV], upright[segment.CenterU]);
            positions.AddRange([z, x, upright[segment.Radius]]);
            return (FamilyArcSegment?)(segment with { CenterU = positions.Count - 3, CenterV = positions.Count - 2, Radius = positions.Count - 1 });
        }).ToList();
        var leaning = new FamilyRevolution(50, [corners], 2, 1, 1, 0, new Dictionary<FamilyFaceKey, int>(), null, null, [arcs])
        {
            Lean = lean, AxisAlong = 2,
        };
        return (leaning, [.. positions], upright, straight);
    }

    // An arc that ends where the relations put it is turned with the rest: the leaning solid is the upright one turned about the
    // start of the axis, the arc and its facets among it.
    [Theory]
    [InlineData(0.5)]
    [InlineData(-0.35)]
    public void ARevolutionWithAnArcAboutALeaningAxisIsTheUprightOneTurned(double lean)
    {
        var (revolution, positions, upright, straight) = DomedLeaning(lean);
        var before = FamilyRevolutionBuilder.Faces(straight, upright, _ => 0);
        var after = FamilyRevolutionBuilder.Faces(revolution, positions, _ => 0);

        Assert.Equal(before.Count, after.Count);
        double[] Turn(double[] p) => [p[0] * Math.Cos(lean) + p[2] * Math.Sin(lean), p[1], -p[0] * Math.Sin(lean) + p[2] * Math.Cos(lean)];
        foreach (var (a, b) in before.Zip(after))
        {
            Assert.Equal(a.OuterVertices!.Count, b.OuterVertices!.Count);
            foreach (var (pa, pb) in a.OuterVertices.Select(Turn).Zip(b.OuterVertices))
                Assert.True(pa.Zip(pb).All(pair => Math.Abs(pair.First - pair.Second) < 1e-9), $"{string.Join(",", pa)} vs {string.Join(",", pb)}");
        }
    }

    // A curve cut as one straight piece has its corners on its two rims, which a cone has too: neither the lean of the axis nor a
    // corner on a chord of a rim makes it a curve. Cut in more pieces it has corners between the rims.
    [Theory]
    [InlineData(0)]
    [InlineData(0.5)]
    [InlineData(-0.35)]
    public void OnlyACornerBetweenTheRimsTellsACurveFromACone(double lean)
    {
        var (revolution, positions, upright, straight) = DomedLeaning(lean);
        if (lean == 0) (revolution, positions) = (straight, upright);
        int arc = Enumerable.Range(0, revolution.Arcs![0].Count).Single(i => revolution.Arcs[0][i] != null);
        var key = new FamilyFaceKey(FamilyFaceKind.Side, 0, arc);
        List<GeoFace> Patches(int pieces)
        {
            var cut = revolution with { Arcs = [[.. revolution.Arcs[0].Select(one => one is { } segment ? segment with { Facets = pieces } : one)]] };
            var keys = new List<FamilyFaceKey>();
            var faces = FamilyRevolutionBuilder.Faces(cut, positions, own => { keys.Add(own); return 0; });
            return [.. faces.Zip(keys).Where(pair => pair.Second == key).Select(pair => pair.First)];
        }
        var cone = Patches(1);

        Assert.False(FamilyRevolutionBuilder.LeavesRims(revolution, positions, key, cone));
        foreach (var ring in cone.Select(face => face.OuterVertices!))
            for (int i = ring.Count - 1; i >= 0; i--)
            {
                var (from, to) = (ring[i], ring[(i + 1) % ring.Count]);
                // The sides of a patch that run about the axis, each a chord of a rim.
                if (Math.Abs(from[1] - to[1]) > 1e-3 && Along(from) is var v && Math.Abs(v - Along(to)) < 1e-9)
                    ring.Insert(i + 1, [.. from.Zip(to, (p, q) => (p + q) / 2)]);
            }
        Assert.Contains(cone, face => face.OuterVertices!.Count > 4);
        Assert.False(FamilyRevolutionBuilder.LeavesRims(revolution, positions, key, cone));
        Assert.True(FamilyRevolutionBuilder.LeavesRims(revolution, positions, key, Patches(2)));

        double Along(double[] p) => p[0] * Math.Sin(lean) + p[2] * Math.Cos(lean);
    }

    public static IEnumerable<object[]> Frames() =>
        from normal in new[] { 0, 1, 2 }
        from axis in new[] { 0, 1, 2 }
        where axis != normal
        from lean in new[] { 0.5, -0.35 }
        select new object[] { normal, axis, lean };

    // The domed profile in every pair of axes the turn can have (the arc names its centre along the two axes that follow the normal,
    // so which of them is the axis changes with the pair): turned about a leaning axis it is the upright solid in that frame turned.
    [Theory]
    [MemberData(nameof(Frames))]
    public void AnArcAboutALeaningAxisIsTheUprightOneTurnedInEveryFrame(int normal, int axis, double lean)
    {
        var canonical = Assert.Single(SyntheticRevolution.Domed().Revolutions);
        double[] upright = [.. SyntheticRevolution.Domed().Variables.Select(variable => variable.Stored)];
        int across = 3 - normal - axis;
        // The canonical frame has X across, Y as the normal and Z as the axis.
        int[] to = [across, normal, axis];
        FamilyVertex Place(FamilyVertex corner)
        {
            int[] nodes = new int[3];
            (nodes[to[0]], nodes[to[1]], nodes[to[2]]) = (corner.X, corner.Y, corner.Z);
            return new(nodes[0], nodes[1], nodes[2]);
        }
        bool axisFirst = (normal + 1) % 3 == axis;
        FamilyArcSegment? Arc(FamilyArcSegment? arc) => arc is not { } segment ? null
            : segment with { CenterU = axisFirst ? segment.CenterU : segment.CenterV, CenterV = axisFirst ? segment.CenterV : segment.CenterU };
        var straight = canonical with
        {
            Loops = [[.. canonical.Loops[0].Select(Place)]], Axis = axis, Normal = normal, Arcs = [[.. canonical.Arcs![0].Select(Arc)]],
        };
        var positions = new List<double> { upright[0], 0, 0 };
        (double Across, double Axis) Turned(double x, double z) => (x * Math.Cos(lean) + z * Math.Sin(lean), -x * Math.Sin(lean) + z * Math.Cos(lean));
        var loop = canonical.Loops[0].Select(corner =>
        {
            var (x, z) = Turned(upright[corner.X], upright[corner.Z]);
            positions.AddRange([x, z]);
            int[] nodes = new int[3];
            (nodes[to[0]], nodes[to[1]], nodes[to[2]]) = (positions.Count - 2, corner.Y, positions.Count - 1);
            return new FamilyVertex(nodes[0], nodes[1], nodes[2]);
        }).ToList();
        var arcs = canonical.Arcs![0].Select(arc =>
        {
            if (arc is not { } segment) return (FamilyArcSegment?)null;
            var (x, z) = Turned(upright[segment.CenterV], upright[segment.CenterU]);
            positions.AddRange([x, z, upright[segment.Radius]]);
            int acrossNode = positions.Count - 3, axisNode = positions.Count - 2;
            return segment with
            {
                CenterU = axisFirst ? axisNode : acrossNode, CenterV = axisFirst ? acrossNode : axisNode, Radius = positions.Count - 1,
            };
        }).ToList();
        // The axis starts at the origin: variable 1 is its place across, variable 2 along.
        var leaning = canonical with { Loops = [loop], Axis = axis, Normal = normal, Arcs = [arcs], AxisPosition = 1, Lean = lean, AxisAlong = 2 };
        var before = FamilyRevolutionBuilder.Faces(straight, upright, _ => 0);
        var after = FamilyRevolutionBuilder.Faces(leaning, positions, _ => 0);

        double[] Turn(double[] p)
        {
            var (x, z) = Turned(p[across], p[axis]);
            double[] result = [.. p];
            (result[across], result[axis]) = (x, z);
            return result;
        }
        static string Key(IEnumerable<double[]> corners) =>
            string.Join(";", corners.Select(p => string.Join(",", p.Select(c => Math.Round(c, 6) + 0.0))).OrderBy(text => text, StringComparer.Ordinal));
        Assert.Equal(before.Count, after.Count);
        Assert.Equal(before.Select(face => Key(face.OuterVertices!.Select(Turn))).Order(StringComparer.Ordinal),
            after.Select(face => Key(face.OuterVertices!)).Order(StringComparer.Ordinal));
    }

    // A part turn about a leaning axis starts from the plane of the sketch as one about an upright axis does.
    [Theory]
    [InlineData(0.6, 1)]
    [InlineData(-0.6, -1)]
    public void APartTurnAboutALeaningAxisIsTheUprightPartTurnTurned(double lean, int sense)
    {
        var straight = Assert.Single(SyntheticRevolution.Leaning(0).Revolutions) with { StartAngle = 0.2, EndAngle = 1.4, Sense = sense };
        var tilted = Assert.Single(SyntheticRevolution.Leaning(lean).Revolutions) with { StartAngle = 0.2, EndAngle = 1.4, Sense = sense };
        var before = FamilyRevolutionBuilder.Faces(straight, [.. SyntheticRevolution.Leaning(0).Variables.Select(v => v.Stored)], _ => 0);
        var after = FamilyRevolutionBuilder.Faces(tilted, [.. SyntheticRevolution.Leaning(lean).Variables.Select(v => v.Stored)], _ => 0);

        Assert.Equal(before.Count, after.Count);
        double[] Turn(double[] p) => [p[0] * Math.Cos(lean) + p[2] * Math.Sin(lean), p[1], -p[0] * Math.Sin(lean) + p[2] * Math.Cos(lean)];
        foreach (var (a, b) in before.Zip(after))
            foreach (var (pa, pb) in a.OuterVertices!.Select(Turn).Zip(b.OuterVertices!))
                Assert.True(pa.Zip(pb).All(pair => Math.Abs(pair.First - pair.Second) < 1e-9));
    }

    /// <summary>The axis of <see cref="OnMovingPlane"/> drawn from the top down, its end (at the level) on the moving plane and its
    /// start (at the height) held along Z only: nothing but the slope places the start along X.</summary>
    private static FamilyRecords WithStartHalfHeld()
    {
        var records = OnMovingPlane();
        return records with
        {
            Lines = [.. records.Lines.Select(line => line.Id == SyntheticRevolution.AxisLine ? line with { Start = [-1.6, 0, 2], End = [-1, 0, 0] } : line)],
            Dimensions =
            [
                .. records.Dimensions.Where(dimension => dimension.Id is not (31 or 36)),
                SyntheticFamily.Alignment(31, 0, (7, 0, -1), (SyntheticRevolution.AxisLine, 0, 1)),
                SyntheticFamily.Alignment(36, 2, (4, 0, -1), (SyntheticRevolution.AxisLine, 0, 1)),
                SyntheticFamily.Alignment(37, 2, (5, 0, -1), (SyntheticRevolution.AxisLine, 0, 0)),
            ],
        };
    }

    [Fact]
    public void AStartOfALeaningAxisThatOnlyItsSlopePlacesStaysWhereItIsDrawn()
    {
        Assert.Null(Solve(WithStartHalfHeld(), 1).Refusal);

        Assert.Equal("inconsistent", Solve(WithStartHalfHeld(), 2).Refusal?.Code);
    }
}
