using RvtIO.BuiltIns;
using RvtIO.Families;
using RvtIO.Meshes;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>A revolution that turns its profile through less than a whole turn: the surfaces its curves turn into run between
/// its start and end angles, and the profile closes the solid at each end.</summary>
public class FamilyPartTurnTests
{
    private static FamilyModel Model(FamilyRecords records)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.Null(refusal);
        return model!;
    }

    private static double[] Stored(FamilyModel model) => [.. model.Variables.Select(variable => variable.Stored)];

    /// <summary>The cylinder of radius 1 and height 2 of <see cref="SyntheticRevolution.Cylinder"/>, drawn in the plane Y = 0
    /// whose normal is +Y, on the side +X of its axis Z, turned from <paramref name="start"/> to <paramref name="end"/> as Revit
    /// stores the angles of a revolution.</summary>
    private static FamilyRecords Turned(double start, double end, double[]? normal = null) =>
        SyntheticRevolution.Cylinder() with
        {
            Revolutions = [SyntheticRevolution.Turn() with { StartAngle = start, EndAngle = end, PlaneNormal = normal ?? [0, 1, 0] }],
        };

    private static List<GeoFace> Faces(FamilyModel model, double[] positions) =>
        FamilyRevolutionBuilder.Faces(Assert.Single(model.Revolutions), positions, _ => 0);

    private static IEnumerable<double[]> Corners(IEnumerable<GeoFace> faces) =>
        faces.SelectMany(face => face.OuterVertices!.Concat(face.InnerVertices?.SelectMany(hole => hole) ?? []));

    // Revit turns a profile by a positive angle away from the side the normal of its sketch plane points to, whichever way its
    // axis line runs: so do the stored faces of the revolutions of less than a turn read, with start and end angles of either sign
    // and either order, and profiles on either side of the axis.
    [Theory]
    [InlineData(0, 90, false, false, -1)]
    [InlineData(-90, 0, false, false, 1)]
    [InlineData(90, 0, false, false, -1)]
    [InlineData(0, 90, true, false, 1)]
    [InlineData(0, 90, false, true, -1)]
    public void APartTurnTurnsItsProfileAwayFromTheSideTheNormalOfItsSketchPlanePointsTo(double start, double end,
        bool normalFlipped, bool axisReversed, int towards)
    {
        var records = Turned(start * Math.PI / 180, end * Math.PI / 180, normalFlipped ? [0, -1, 0] : null);
        if (axisReversed)
            records = records.WithLine(SyntheticRevolution.AxisLine, line => line with { Start = [0, 0, 2], End = [0, 0, 0] });
        var model = Model(records);

        var corners = Corners(Faces(model, Stored(model))).ToList();

        // A quarter turn from the profile on +X: every corner on one side of the plane of the sketch, and the side reaches the
        // radius there.
        Assert.All(corners, corner => Assert.True(corner[1] * towards >= -1e-9, string.Join(",", corner)));
        Assert.Contains(corners, corner => Math.Abs(corner[0]) < 1e-9 && Math.Abs(corner[1] - towards) < 1e-9);
        Assert.All(corners, corner => Assert.True(corner[0] >= -1e-9, string.Join(",", corner)));
    }

    // The number of equal steps a turn is cut into when shown: those of a whole turn cut into Facets, as many as it takes.
    private static int Steps(double turn) => (int)Math.Ceiling(turn / (2 * Math.PI) * FamilyRevolutionBuilder.Facets - 1e-9);

    [Theory]
    [InlineData(0, 90)]
    [InlineData(-30, 200)]
    [InlineData(45, -270)]
    public void APartTurnIsTheSolidItsProfileSweepsBetweenItsAngles(double start, double end)
    {
        var model = Model(Turned(start * Math.PI / 180, end * Math.PI / 180));
        double turn = Math.Abs(end - start) * Math.PI / 180;
        int steps = Steps(turn);

        var faces = Faces(model, Stored(model));

        // A prism of height 2 on the polygon of the steps inscribed in the circle of radius 1, with the axis as a corner.
        Assert.Equal(2 * steps * Math.Sin(turn / steps) / 2, SyntheticSweep.Volume(faces), 1e-9);
    }

    [Fact]
    public void APartTurnHasASectorAtEachEndOfTheAxisAStripPerStepAndTheProfileAtEachEndOfTheTurn()
    {
        var model = Model(Turned(0, Math.PI / 2));
        var keys = new List<FamilyFaceKey>();

        FamilyRevolutionBuilder.Faces(Assert.Single(model.Revolutions), Stored(model), key =>
        {
            keys.Add(key);
            return 0;
        });

        // Lines 0 and 2 of the loop are the bottom and the top, 1 is the side, 3 lies on the axis.
        Assert.Equal(1, keys.Count(key => key == new FamilyFaceKey(FamilyFaceKind.Side, 0, 0)));
        Assert.Equal(Steps(Math.PI / 2), keys.Count(key => key == new FamilyFaceKey(FamilyFaceKind.Side, 0, 1)));
        Assert.Equal(1, keys.Count(key => key == new FamilyFaceKey(FamilyFaceKind.Side, 0, 2)));
        Assert.Equal(1, keys.Count(key => key == new FamilyFaceKey(FamilyFaceKind.StartCap, 0)));
        Assert.Equal(1, keys.Count(key => key == new FamilyFaceKey(FamilyFaceKind.EndCap, 0)));
        Assert.Equal(Steps(Math.PI / 2) + 4, keys.Count);
    }

    [Fact]
    public void EveryFaceOfAPartTurnFacesOutOfTheSolid()
    {
        var model = Model(Turned(0, Math.PI / 2));
        // A point inside: half way out along the middle of the turn, at half the height.
        double[] middle = [0.5 * Math.Cos(Math.PI / 4), -0.5 * Math.Sin(Math.PI / 4), 1];

        foreach (var face in Faces(model, Stored(model)))
        {
            var corner = face.OuterVertices![0];
            Assert.True(face.Normal.Zip(corner.Zip(middle, (c, m) => c - m), (n, d) => n * d).Sum() > 0,
                $"{string.Join(",", face.Normal)} at {string.Join(",", corner)}");
        }
    }

    // A ring from 1 to 2 from the axis Z and from 0 to 1 high, with a hollow from 1.25 to 1.75 and 0.25 to 0.75, drawn in the
    // plane Y = 0 on the side -X of the axis, turned from 0 to the angle toward +Y.
    private static (FamilyRevolution Revolution, double[] Positions) Ring(double turn)
    {
        double[] positions = [0, 0, -1, -2, 0, 1, -1.25, -1.75, 0.25, 0.75];
        IReadOnlyList<FamilyVertex> Rectangle(int inner, int outer, int bottom, int top) =>
            [new(inner, 1, bottom), new(outer, 1, bottom), new(outer, 1, top), new(inner, 1, top)];
        return (new FamilyRevolution(7, [Rectangle(2, 3, 4, 5), Rectangle(6, 7, 8, 9)], 2, 1, 0, 1,
            new Dictionary<FamilyFaceKey, int>(), null, null) { StartAngle = 0, EndAngle = turn }, positions);
    }

    [Fact]
    public void APartTurnOfAProfileWithAHoleHasTheHoleInEachEndAndTurnsWhereItsAnglesSayOnEitherSideOfTheAxis()
    {
        double turn = 1.5 * Math.PI;
        var (revolution, positions) = Ring(turn);
        int steps = Steps(turn);

        var faces = FamilyRevolutionBuilder.Faces(revolution, positions, _ => 0);

        double sector = steps * Math.Sin(turn / steps) / 2;
        Assert.Equal(sector * ((4 - 1) * 1 - (1.75 * 1.75 - 1.25 * 1.25) * 0.5), SyntheticSweep.Volume(faces), 1e-9);
        // The profile on -X turns toward +Y first, on to +X and ends on -Y: nothing is in the quarter between -Y and -X.
        Assert.DoesNotContain(Corners(faces), corner => corner[0] < -1e-9 && corner[1] < -1e-9);
        Assert.Contains(Corners(faces), corner => Math.Abs(corner[0]) < 1e-9 && Math.Abs(corner[1] + 2) < 1e-9);
        Assert.Equal(2, faces.Count(face => face.InnerVertices is [_]));
    }

    [Fact]
    public void APartTurnMatchesAChordAcrossThePolarAngleWrap()
    {
        var model = Model(Turned(15 * Math.PI / 180, 285 * Math.PI / 180));
        var revolution = Assert.Single(model.Revolutions);
        var positions = Stored(model);
        var faces = Faces(model, positions);
        double Angle(double[] point) => Math.Atan2(point[1], point[0]);
        var side = Assert.Single(faces, face => face.OuterVertices is { Count: 4 } ring
            && ring.All(p => Math.Abs(p[0] * p[0] + p[1] * p[1] - 1) < 1e-9)
            && Enumerable.Range(0, 4).Any(i => Math.Abs(Angle(ring[i]) - Angle(ring[(i + 1) % 4])) > Math.PI));
        var outer = side.OuterVertices!;
        int at = Enumerable.Range(0, 4).First(i => Math.Abs(Angle(outer[i]) - Angle(outer[(i + 1) % 4])) > Math.PI);
        double[] midpoint = [.. outer[at].Zip(outer[(at + 1) % 4], (a, b) => (a + b) / 2)];
        var trimmed = new GeoFace(side.Origin, side.Normal) { OuterVertices = [.. outer.Take(at + 1), midpoint, .. outer.Skip(at + 1)] };

        Assert.NotNull(FamilyRevolutionBuilder.Match(revolution, positions, [.. faces.Select(face => face == side ? trimmed : face)]));
    }

    [Fact]
    public void TheStoredFacesOfAPartTurnMatchItsSurfacesAndBothEnds()
    {
        var model = Model(Turned(0, Math.PI / 2));
        var revolution = Assert.Single(model.Revolutions);
        var positions = Stored(model);

        var matched = FamilyRevolutionBuilder.Match(revolution, positions, Faces(model, positions));

        Assert.NotNull(matched);
        Assert.Equal(5, matched!.Count);
        Assert.Contains(new FamilyFaceKey(FamilyFaceKind.StartCap, 0), matched.Keys);
        Assert.Contains(new FamilyFaceKey(FamilyFaceKind.EndCap, 0), matched.Keys);
    }

    // A circle of a part turn is open: its corners lie between the ends of the turn, and two of them are a circle (a turn of one section
    // has no more). A corner of the side that the file leaves half way along the top edge, where another form trims it, is on a side of
    // the polygon of that circle, and is no corner of the part turn where nothing says so.
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void ACornerHalfWayAlongTheChordOfAnOpenCircleOfTwoCornersIsOnTheSurface(bool offTheChord, bool matches)
    {
        var model = Model(Turned(0, Math.PI / 12));
        var revolution = Assert.Single(model.Revolutions);
        var positions = Stored(model);
        var faces = Faces(model, positions);
        // The side of the cylinder: every corner one from the axis. Its top edge is the pair of corners at the height 2.
        var side = faces.Single(face => face.OuterVertices!.All(corner => Math.Abs(Math.Sqrt(corner[0] * corner[0] + corner[1] * corner[1]) - 1) < 1e-9));
        var ring = side.OuterVertices!;
        int first = Enumerable.Range(0, ring.Count).First(i => Math.Abs(ring[i][2] - 2) < 1e-9 && Math.Abs(ring[(i + 1) % ring.Count][2] - 2) < 1e-9);
        var next = ring[(first + 1) % ring.Count];
        double lift = offTheChord ? 0.01 : 0;
        double[] middle = [(ring[first][0] + next[0]) / 2, (ring[first][1] + next[1]) / 2, 2 + lift];
        var changed = new GeoFace(side.Origin, side.Normal) { OuterVertices = [.. ring.Take(first + 1), middle, .. ring.Skip(first + 1)] };

        var matched = FamilyRevolutionBuilder.Match(revolution, positions, [.. faces.Select(face => face == side ? changed : face)]);

        Assert.Equal(matches, matched != null);
    }

    // The faces as Revit would store them for a turn the other way, or without an end, or of a whole turn, are not the part turn.
    [Theory]
    [InlineData("turned the other way")]
    [InlineData("without the profile at the end")]
    [InlineData("turned further")]
    public void StoredFacesOfAnotherTurnDoNotMatchAPartTurn(string change)
    {
        var model = Model(Turned(0, Math.PI / 2));
        var revolution = Assert.Single(model.Revolutions);
        var positions = Stored(model);
        var faces = change switch
        {
            "turned the other way" => Faces(Model(Turned(-Math.PI / 2, 0)), positions),
            "turned further" => Faces(Model(Turned(0, Math.PI)), positions),
            _ => Faces(model, positions),
        };
        if (change == "without the profile at the end")
            faces.RemoveAt(faces.Count - 1);

        Assert.Null(FamilyRevolutionBuilder.Match(revolution, positions, faces));
    }

    [Fact]
    public void AWholeTurnDoesNotMatchTheFacesOfAPartTurn()
    {
        var model = Model(SyntheticRevolution.Cylinder());
        var positions = Stored(model);

        Assert.Null(FamilyRevolutionBuilder.Match(Assert.Single(model.Revolutions), positions,
            Faces(Model(Turned(0, 1.5 * Math.PI)), positions)));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 3 * Math.PI)]
    [InlineData(-Math.PI, 1.5 * Math.PI)]
    public void ARevolutionThatTurnsThroughNothingOrMoreThanATurnIsRefused(double start, double end)
    {
        var (model, refusal) = FamilyModelBuilder.Build(Turned(start, end));

        Assert.Null(model);
        Assert.Equal("unsupported-construct", refusal!.Code);
        Assert.Contains("sweep of 50", refusal.Detail);
    }

    [Fact]
    public void AWholeTurnFromAnotherStartIsTheWholeTurnFromTheProfile()
    {
        var whole = Model(SyntheticRevolution.Cylinder());
        var shifted = Model(Turned(-Math.PI, Math.PI));
        var positions = Stored(whole);

        var expected = Faces(whole, positions);
        var actual = Faces(shifted, positions);

        Assert.Equal(expected.Count, actual.Count);
        foreach (var (a, b) in expected.Zip(actual)) Assert.Equal(a.OuterVertices!.SelectMany(c => c), b.OuterVertices!.SelectMany(c => c));
    }

    private const long Angle = 110;

    /// <summary><see cref="Turned"/> with the angle the turn ends at given by the parameter 110, or the one it starts at.</summary>
    private static FamilyRecords Driven(double start, double end, bool startDriven = false) => Turned(start, end) with
    {
        Associations = [new(50, (long)(startDriven ? BuiltInParameter.REVOLUTION_START_ANGLE : BuiltInParameter.REVOLUTION_END_ANGLE), Angle)],
    };

    private static Dictionary<long, double> Type(double? angle)
    {
        var values = new Dictionary<long, double> { [100] = 1, [101] = 2 };
        if (angle is double given) values[Angle] = given;
        return values;
    }

    // A parameter gives the angle as the file stores it: each type turns the profile as a revolution stored with that angle does.
    [Theory]
    [InlineData(Math.PI / 3, false)]
    [InlineData(-0.7 * Math.PI, false)]
    [InlineData(-Math.PI / 4, true)]
    public void EachTypeTurnsTheProfileToTheAngleItsParameterGives(double angle, bool startDriven)
    {
        var model = Model(Driven(0, Math.PI / 2, startDriven));
        var revolution = Assert.Single(model.Revolutions);
        var positions = Stored(model);

        var (turned, refusal) = revolution.TurnedBy(Type(angle));

        Assert.Null(refusal);
        var expected = Faces(Model(startDriven ? Turned(angle, Math.PI / 2) : Turned(0, angle)), positions);
        var actual = FamilyRevolutionBuilder.Faces(turned!, positions, _ => 0);
        Assert.Equal(expected.Count, actual.Count);
        foreach (var (a, b) in expected.Zip(actual)) Assert.Equal(a.OuterVertices!.SelectMany(c => c), b.OuterVertices!.SelectMany(c => c));
    }

    // An angle that gives a whole turn makes the whole turn from the profile, without its ends.
    [Fact]
    public void ATypeWhoseAngleGivesAWholeTurnTurnsTheWholeTurn()
    {
        var model = Model(Driven(0, Math.PI / 2));
        var positions = Stored(model);

        var (turned, refusal) = Assert.Single(model.Revolutions).TurnedBy(Type(-2 * Math.PI));

        Assert.Null(refusal);
        Assert.True(turned!.IsWholeTurn);
        Assert.Equal(Faces(Model(SyntheticRevolution.Cylinder()), positions).Count, FamilyRevolutionBuilder.Faces(turned, positions, _ => 0).Count);
    }

    [Theory]
    [InlineData(0.0, "unsupported-construct", "sweep of 50")]
    [InlineData(3 * Math.PI, "unsupported-construct", "sweep of 50")]
    [InlineData(null, "underdetermined", "110")]
    public void ATypeThatGivesNoTurnOrNoAngleIsRefused(double? angle, string code, string detail)
    {
        var model = Model(Driven(0, Math.PI / 2));

        var (turned, refusal) = Assert.Single(model.Revolutions).TurnedBy(Type(angle));

        Assert.Null(turned);
        Assert.Equal(new RvtFamilyRefusal(code, detail), refusal);
    }

    // The saved type gives the angle the file stores the revolution at: another is not the stored state.
    [Theory]
    [InlineData(Math.PI / 2, true)]
    [InlineData(Math.PI / 3, false)]
    public void TheSavedTypeGivesTheStoredAngle(double angle, bool reproduced)
    {
        var model = Model(Driven(0, Math.PI / 2));
        var stored = new Dictionary<int, IReadOnlyList<GeoFace>> { [50] = Faces(model, Stored(model)) };

        var refusal = FamilySavedState.Check(model, Type(angle), (_, _) => 0, stored);

        Assert.Equal(reproduced ? null : new RvtFamilyRefusal("saved-state-mismatch", "relation of 50"), refusal);
    }

    // The fixture is a bend whose revolution ends at the angle of a parameter: the saved type gives the angle the file stores,
    // and is computed, with the file's facets and smooth.
    [SkippableFact]
    public void TheSavedTypeOfABendTurnedToTheAngleOfAParameterIsComputed()
    {
        var document = RvtDocument.Open(TestFiles.FindRelative("families/angle-parameter-elbow.rfa"), new RvtReaderOptions { R22Layout = true });
        var family = document.RawData.Family!;
        var revolutions = family.Records!.Revolutions!.Select(revolution => revolution.Id).ToHashSet();

        Assert.Contains(family.Records.Associations, association => revolutions.Contains(association.ElementId)
            && association.ElementPropertyId == (long)BuiltInParameter.REVOLUTION_END_ANGLE);
        Assert.Null(ElementMeshes.ComputeFamilyType(document, family.Types!.CurrentIndex).Refusal);
        Assert.Null(ElementMeshes.ComputeFamilyType(document, family.Types.CurrentIndex, true).Refusal);
    }

    // The fixture is a block cut by voids that turn their profiles through part of a turn, on either side of their axes: the
    // stored faces of the cut block match the part turns, and every type is computed, with the file's facets and smooth.
    [SkippableFact]
    public void EveryTypeOfABlockCutByPartTurnsIsComputed()
    {
        var document = RvtDocument.Open(TestFiles.FindRelative("families/part-turn-voids.rfa"), new RvtReaderOptions { R22Layout = true });
        var family = document.RawData.Family!;

        Assert.Contains(family.Records!.Revolutions!,
            revolution => Math.Abs(Math.Abs(revolution.EndAngle - revolution.StartAngle) - 2 * Math.PI) > 1e-6);
        Assert.All(Enumerable.Range(0, family.Types!.Types.Count), index =>
        {
            Assert.Null(ElementMeshes.ComputeFamilyType(document, index).Refusal);
            Assert.Null(ElementMeshes.ComputeFamilyType(document, index, true).Refusal);
        });
    }
}
