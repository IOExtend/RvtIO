using RvtIO.Families;
using RvtIO.Meshes;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

// An instance turned by a labelled angle (FamilyAngleTurn), computed by the page as by C#: the loaded cylinder stands at
// (1.5, 0.25, 2) and turns about the first axis by the change of the label from the angle stored. The comparisons are skipped
// without Node on the PATH.
public partial class FamilyTypeProgramTests
{
    private const long SpinLabel = 410;

    private static (long, double)[] Spinning(double? label) =>
        [.. Type(1, 2), .. label is double given ? new[] { (SpinLabel, given) } : []];

    private static (FamilyPreparation Prepared, FamilyRecords Host) Spun()
    {
        var (prepared, host) = StandIn(Revolved(), Identity, SavedRevolved,
            new Dictionary<long, double> { [SyntheticSweep.Width] = 1, [SyntheticSweep.Height] = 2 });
        var model = prepared.Model!;
        var spin = new FamilyAngleTurn(SpinLabel, Math.PI / 4, 1, 2, 1);
        return (prepared with { Model = model with { Placements = [model.Placements.Single() with { Spin = spin }] } }, host);
    }

    [SkippableFact]
    public void AnInstanceTurnedByALabelledAngleIsComputedAsInCSharp()
    {
        var (prepared, host) = Spun();

        var codes = AssertSameNested(prepared, host, Spinning(Math.PI / 4), Spinning(0.5), Spinning(1.2), Spinning(Math.PI / 4 + 1));

        Assert.Equal(["", "", "", ""], codes);
    }

    [SkippableFact]
    public void ALabelThatIsMissingOrTurnsMoreThanAQuarterIsRefusedAsInCSharp()
    {
        var (prepared, host) = Spun();

        var codes = AssertSameNested(prepared, host, Spinning(null), Spinning(Math.PI / 4 + 1.6), Spinning(0), Spinning(Math.PI));

        Assert.Equal(["underdetermined", "unsupported-construct", "unsupported-construct", "unsupported-construct"], codes);
    }

    // The form that stands for the face the family is placed on is not drawn, whether the instance is turned or not: the page
    // leaves it out of the faces it places, as C# does.
    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFormThatStandsForTheFaceIsNotDrawnInATurnedInstanceAsInCSharp(bool spun)
    {
        var loaded = LoadedWith(Revolved(), Notch, BoxBeside, voided: false);
        var (prepared, host) = StandIn(loaded, Identity, SavedRevolved, Own(true));
        var state = prepared.Nested![Standing];
        var shape = new NestedShape
        {
            Link = state.Shape.Link, Model = state.Shape.Model, Formulas = state.Shape.Formulas, TypeValues = state.Shape.TypeValues, StandIn = Beside,
        };
        var model = prepared.Model!;
        var placement = spun ? model.Placements.Single() with { Spin = new FamilyAngleTurn(SpinLabel, Math.PI / 4, 1, 2, 1) } : model.Placements.Single();
        prepared = prepared with
        {
            Model = model with { Placements = [placement] },
            Nested = new Dictionary<int, NestedPlacementState> { [Standing] = state with { Shape = shape } },
        };

        var codes = AssertSameNested(prepared, host, spun ? Spinning(Math.PI / 4) : Type(1, 2), spun ? Spinning(0.5) : Type(1.4, 2));

        Assert.Equal(["", ""], codes);
        // The box beside the cylinder (2 to 3 along the first axis from the instance) is not part of what is drawn.
        var bounds = Bounds(ElementMeshes.ComputeShape(prepared, host, (spun ? Spinning(Math.PI / 4) : Type(1, 2)).ToDictionary(item => item.Item1, item => item.Item2),
            MaterialOf, ElementMeshes.SmoothFacets));
        Assert.True(bounds[1] < 1.5 + 2, $"the box beside is drawn: {bounds[1]}");
    }

    // The instance of the file stands at the height of one parameter and is the quad at that height as the file stores it, placed from
    // the corners (0, 0)-(1, 1) of its own plane; the types give it the width the file stores, or not.
    private static (FamilyPreparation Prepared, GeoFace Stored) CarriedAt(Func<FamilyPlacement, FamilyPlacement> turn, double[][]? basis = null, double? labelInput = null)
    {
        basis ??= [[1, 0, 0], [0, 1, 0], [0, 0, 1]];
        var model = new FamilyModel([new(0, true), new(0, true), new(1, false), new(1, false)],
            [new([new(3, 1)], Height, 1, 0, 70), new([new(2, 1)], null, 1, 1, 71, IsWeak: true),
                new([new(2, 1), new(3, -1)], null, 1, 0, 80, IsWeak: true, WorkPlane: true)], [])
        {
            Placements = [turn(new FamilyPlacement(80, 61, 61, [0, 1, 2], basis, Visible))],
        };
        var held = FamilyNested.Place(basis, [0, 0, 1], [0, 0, 1], [[0, 0, 0], [1, 0, 0], [1, 1, 0], [0, 1, 0]], null);
        held.RenderStyleId = 7;
        var prepared = new FamilyPreparation(model, new Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace>(), [80], null)
        {
            Carried = new Dictionary<int, CarriedInstance>
            {
                [80] = new([held], new Dictionary<long, double?> { [Width] = 1, [SpinLabel] = labelInput }.Where(item => item.Key == Width || labelInput != null)
                    .ToDictionary(item => item.Key, item => item.Value), new("unsupported-construct", "nested family 5: forms that a parameter hides")),
            },
        };
        return (prepared, held);
    }

    private const long StandEnd = 420;

    // An instance of the file that stands off the axis of the revolution it is on, on the cap of a turn the file runs from a quarter
    // turn down to none: the stored shape turns about the axis with the cap, as the page computes it, or the type is refused.
    [SkippableFact]
    public void AnInstanceOffTheAxisOfARevolutionIsTurnedAboutItAsInCSharp()
    {
        double[][] basis = [[1, 0, 0], [0, 1, 0], [0, 0, 1]];
        // The origin (0.5, 0, 1) and the axis, which stands at (0, 0) across the two axes of the turn, are all held as stored.
        var model = new FamilyModel([new(0.5, true), new(0, true), new(1, true), new(0, true), new(0, true)], [], [])
        {
            Placements =
            [
                new FamilyPlacement(80, 61, 61, [0, 1, 2], basis, Visible)
                {
                    Turn = new FamilyStandTurn(5, null, Math.PI / 2, StandEnd, 0, true, 0, 1, -1) { Frame = new(0, 1, 3, 4) },
                },
            ],
        };
        var held = FamilyNested.Place(basis, [0.5, 0, 1], [0, 0, 1], [[0, 0, 0], [1, 0, 0], [1, 1, 0], [0, 1, 0]], null);
        held.RenderStyleId = 7;
        var prepared = new FamilyPreparation(model, new Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace>(), [80], null)
        {
            Carried = new Dictionary<int, CarriedInstance>
            {
                [80] = new([held], new Dictionary<long, double?> { [Width] = 1 }, new("unsupported-construct", "nested family 5: forms that a parameter hides")),
            },
        };

        var codes = AssertSame(prepared, [(Width, 1), (Visible, 1), (StandEnd, 0)], [(Width, 1), (Visible, 1), (StandEnd, -0.5)],
            [(Width, 1), (Visible, 1), (StandEnd, 0.3)], [(Width, 1), (Visible, 1), (StandEnd, 2)], [(Width, 1), (Visible, 1)]);

        Assert.Equal(["", "", "", "unsupported-construct", "underdetermined"], codes);
        // At the end angle -0.5 the corners are where the family stands turned about the axis by the change of the angle.
        var turn = model.Placements.Single().Turn!;
        double angle = turn.Factor * -0.5;
        var expected = FamilyNested.Place(FamilyBasisTurn.About(basis, 0, 1, angle), FamilyBasisTurn.Point([0.5, 0, 1], 0, 0, 0, 1, angle),
            [0, 0, 1], [[0, 0, 0], [1, 0, 0], [1, 1, 0], [0, 1, 0]], null).OuterVertices!;
        var drawn = Corners(prepared, [(Width, 1), (Visible, 1), (StandEnd, -0.5)]);
        Assert.Equal(4, drawn.Count);
        Assert.All(expected, corner => Assert.Contains(drawn, point => Enumerable.Range(0, 3).All(k => Math.Abs(point[k] - corner[k]) <= 1e-9)));
        // The origin has turned: the quad no longer starts at (0.5, 0) but at the height of 0.5 turned by half a radian.
        Assert.InRange(drawn.Min(point => point[1]), 0.5 * Math.Sin(0.5) - 1e-9, 0.5 * Math.Sin(0.5) + 1e-9);
    }

    [SkippableTheory]
    [InlineData(4, -0.5)]
    [InlineData(200_000, -5e-10)]
    [InlineData(200_000, -2e-9)]
    [InlineData(200_000, -Math.PI / 2 + 5e-10)]
    public void OffAxisStandContactVerticesFollowTheGeneratedCap(double radius, double end)
    {
        var at = new double[] { radius / 2, 0, 0.5 };
        var (model, refusal) = FamilyModelBuilder.Build(FamilyStandTurnTests.OffAxis(at, radius));
        Assert.Null(refusal);
        var placement = Assert.Single(model!.Placements);
        var form = Assert.Single(model.Revolutions);
        // Two radially separated contact edges check both the rotation of the origin and the rotation of the basis.
        var contact = FamilyNested.Place(placement.Basis, at, [0, 1, 0],
            [[0, 0, 0], [radius / 4, 0, 0], [radius / 4, 0, 1], [0, 0, 1]], null);
        var prepared = Prepared(model) with
        {
            Elements = [form.ElementId, placement.ElementId],
            Carried = new Dictionary<int, CarriedInstance>
            {
                [placement.ElementId] = new([contact], new Dictionary<long, double?>(), new("unsupported-construct", "stored contact face")),
            },
        };
        var values = new Dictionary<long, double> { [100] = radius, [101] = 2, [placement.Turn!.EndParameterId!.Value] = end };
        var (turned, why) = form.TurnedBy(values);
        Assert.Null(why);
        var faces = FamilyRevolutionBuilder.Faces(turned!, [.. model.Variables.Select(v => v.Stored)],
            key => key.Kind == FamilyFaceKind.EndCap ? 1 : 0);
        var cap = Assert.Single(faces, face => face.RenderStyleId == 1);

        var shape = ElementMeshes.ComputeShape(prepared, null, values, MaterialOf, ElementMeshes.SmoothFacets);
        var (data, _) = FamilyTypeProgram.Describe(prepared, null, [values], MaterialOf, IsMaterial, Scale, ElementMeshes.SmoothFacets);
        var page = Assert.Single(Run(data));
        Assert.Null(shape.Refusal);
        Assert.Null(page.Refusal);
        var nested = Assert.Single(shape.Elements!, element => element.ElementId == placement.ElementId);
        var pageNested = Assert.Single(page.Elements!, element => element.Id == placement.ElementId);
        Assert.All(new[]
        {
            (Engine: "C#", Vertices: Assert.Single(nested.Meshes).Positions, Scale: 1.0),
            (Engine: "page", Vertices: Assert.Single(pageNested.Meshes).Positions, Scale),
        }, result =>
        {
            Assert.Equal(12, result.Vertices.Length);
            for (int i = 0; i < result.Vertices.Length; i += 3)
            {
                double gap = Enumerable.Range(0, 3).Sum(k => (result.Vertices[i + k] / result.Scale - cap.Origin[k]) * cap.Normal[k]);
                Assert.True(Math.Abs(gap) <= 1e-6, $"{result.Engine} contact vertex {i / 3} is {gap:R} ft from the cap plane");
            }
        });
    }

    private const long LineLabel = 430;

    private static FamilyPreparation OffAxisWithLine(double lineStart)
    {
        double[][] basis = [[1, 0, 0], [0, 1, 0], [0, 0, 1]];
        // 0, 1, 2: origin; 3, 4: axis across and along the sketch normal; 5, 6: where the line starts.
        var model = new FamilyModel([new(0.5, true), new(0, true), new(1, true), new(0, true), new(0, true), new(lineStart, true), new(0, true)], [], [])
        {
            Placements =
            [
                new FamilyPlacement(80, 61, 61, [0, 1, 2], basis, Visible)
                {
                    Turn = new FamilyStandTurn(5, null, Math.PI / 2, StandEnd, 0, true, 0, 1, 1)
                    { Frame = new(0, 1, 3, 4), LineParameterId = LineLabel, LineStored = 0, LineStart = (5, 6), ImageTag = 3 },
                },
            ],
        };
        var held = FamilyNested.Place(basis, [0.5, 0, 1], [0, 0, 1], [[0, 0, 0], [1, 0, 0], [1, 1, 0], [0, 1, 0]], null);
        held.RenderStyleId = 7;
        var prepared = new FamilyPreparation(model, new Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace>(), [80], null)
        {
            Carried = new Dictionary<int, CarriedInstance>
            {
                [80] = new([held], new Dictionary<long, double?> { [Width] = 1 }, new("unsupported-construct", "nested family 5: forms that a parameter hides")),
            },
        };
        return prepared;
    }

    [SkippableFact]
    public void TheLineThatTurnsWithTheCapIsCheckedAsInCSharp()
    {
        var prepared = OffAxisWithLine(0);
        var codes = AssertSame(prepared,
            [(Width, 1), (Visible, 1), (StandEnd, -0.5), (LineLabel, 0.5)],  // holds
            [(Width, 1), (Visible, 1), (StandEnd, -0.5), (LineLabel, 0.4)],   // the label does not follow
            [(Width, 1), (Visible, 1), (StandEnd, -0.5)],                      // no label
            [(Width, 1), (Visible, 1), (StandEnd, 0), (LineLabel, 0)],
            [(Width, 1), (Visible, 1), (StandEnd, 0.5), (LineLabel, -0.5)]);  // a label below zero
        Assert.Equal(["", "unsupported-construct", "underdetermined", "", "unsupported-construct"], codes);
    }

    [SkippableTheory]
    [InlineData(0, 0, "")]
    [InlineData(0, 5e-7, "unsupported-construct")]
    [InlineData(-5e-7, 5e-7, "")]
    [InlineData(5e-7, -5e-7, "unsupported-construct")]
    [InlineData(2e-6, -2e-6, "unsupported-construct")]
    [InlineData(-0.5, 0.5, "")]
    [InlineData(-0.5, 0.5000000000000001, "")]
    [InlineData(-0.5, 0.5000005, "unsupported-construct")]
    [InlineData(-0.5, 0.500002, "unsupported-construct")]
    public void TheLineAndCapTurnsMustMatchToRoundoffAsInCSharp(double end, double label, string code)
    {
        var codes = AssertSame(OffAxisWithLine(0), [(Width, 1), (Visible, 1), (StandEnd, end), (LineLabel, label)]);
        Assert.Equal(code, Assert.Single(codes));
    }

    [SkippableTheory]
    [InlineData(1000, "unsupported-construct")]
    [InlineData(0, "")]
    public void TheLinePivotIsCheckedForSmallTurnsAsInCSharp(double lineStart, string turnedCode)
    {
        var prepared = OffAxisWithLine(lineStart);
        var codes = AssertSame(prepared,
            [(Width, 1), (Visible, 1), (StandEnd, -2e-6), (LineLabel, 2e-6)],
            [(Width, 1), (Visible, 1), (StandEnd, -5e-7), (LineLabel, 5e-7)],
            [(Width, 1), (Visible, 1), (StandEnd, 0), (LineLabel, 0)]);
        Assert.Equal([turnedCode, turnedCode, ""], codes);
    }

    // Of the revolution an instance off the axis stands on, only what the frame names may move (with the instance): a type that moves
    // its profile is refused, as in C#.
    [SkippableFact]
    public void ATypeThatMovesTheProfileUnderAnInstanceOffTheAxisIsRefusedAsInCSharp()
    {
        const long Aside = 431, Grown = 432;
        var prepared = OffAxisWithLine(0);
        var turn = prepared.Model!.Placements[0].Turn!;
        // The axis (3) and the instance (0) move together by a number of the type; the profile (7) by another one.
        prepared = prepared with
        {
            Model = prepared.Model with
            {
                Variables = [new(0.5, false), new(0, true), new(1, true), new(0, false), new(0, true), new(0, false), new(0, true), new(1, false)],
                Equations = [new([new(0, 1), new(3, -1)], null, 1, 0.5, 1), new([new(3, 1)], Aside, 1, 0, 2), new([new(5, 1)], Aside, 1, 0, 4), new([new(7, 1)], Grown, 1, 0, 3)],
                Placements = [prepared.Model.Placements[0] with { Turn = turn with { Fixed = [3, 4, 7] } }],
            },
        };

        var codes = AssertSame(prepared,
            [(Width, 1), (Grown, 1), (Visible, 1), (StandEnd, -0.5), (LineLabel, 0.5), (Aside, 0)],
            [(Width, 1), (Grown, 1), (Visible, 1), (StandEnd, -0.5), (LineLabel, 0.5), (Aside, 0.25)],
            [(Width, 1), (Grown, 1.5), (Visible, 1), (StandEnd, -0.5), (LineLabel, 0.5), (Aside, 0)]);

        Assert.Equal(["", "", "unsupported-construct"], codes);
    }

    // The corners the instance is drawn with, as the distinct points of its meshes.
    private static List<double[]> Corners(FamilyPreparation prepared, IEnumerable<(long, double)> type)
    {
        var shape = ElementMeshes.ComputeShape(prepared, null, type.ToDictionary(item => item.Item1, item => item.Item2), MaterialOf, 0);
        var corners = new List<double[]>();
        foreach (var mesh in Assert.Single(shape.Elements!).Meshes)
            for (int i = 0; i < mesh.Positions.Length; i += 3)
                if (!corners.Any(c => Enumerable.Range(0, 3).All(k => Math.Abs(c[k] - mesh.Positions[i + k]) <= 1e-9)))
                    corners.Add(mesh.Positions[i..(i + 3)]);
        return corners;
    }

    // An instance taken from the file whose stand a labelled angle turns is the stored shape turned with it, about the point it stands
    // at: the corners the loaded family would be placed at by the stand of the type, in C# and in the page.
    [SkippableFact]
    public void AnInstanceTakenFromTheFileThatALabelledAngleTurnsIsTurnedAsInCSharp()
    {
        var (prepared, _) = CarriedAt(placement => placement with { Spin = new FamilyAngleTurn(SpinLabel, Math.PI / 4, 1, 2, 1) });

        var codes = AssertSame(prepared, [(Height, 3), (Width, 1), (Visible, 1), (SpinLabel, Math.PI / 4)],
            [(Height, 3), (Width, 1), (Visible, 1), (SpinLabel, 1.2)], [(Height, 1), (Width, 1), (Visible, 1), (SpinLabel, 0.5)],
            [(Height, 3), (Width, 1), (Visible, 1)], [(Height, 3), (Width, 1), (Visible, 1), (SpinLabel, Math.PI / 4 + 1.6)],
            [(Height, 3), (Width, 2), (Visible, 1), (SpinLabel, 1.2)]);

        Assert.Equal(["", "", "", "underdetermined", "unsupported-construct", "unsupported-construct"], codes);
        // At the height 3 and the label 1.2 the corners are where the family stands turned by the change of the label.
        double[][] basis = FamilyBasisTurn.About([[1, 0, 0], [0, 1, 0], [0, 0, 1]], 1, 2, 1.2 - Math.PI / 4);
        var expected = FamilyNested.Place(basis, [0, 0, 3], [0, 0, 1], [[0, 0, 0], [1, 0, 0], [1, 1, 0], [0, 1, 0]], null).OuterVertices!;
        var drawn = Corners(prepared, [(Height, 3), (Width, 1), (Visible, 1), (SpinLabel, 1.2)]);
        Assert.Equal(4, drawn.Count);
        Assert.All(expected, corner => Assert.Contains(drawn, point => Enumerable.Range(0, 3).All(k => Math.Abs(point[k] - corner[k]) <= 1e-9)));
        // Turned, the quad no longer lies at one height.
        Assert.True(drawn.Max(point => point[2]) - drawn.Min(point => point[2]) > 0.1);
    }

    [SkippableFact]
    public void AThinStoredFaceFarFromTheOriginKeepsItsShapeWhenTurnedInThePage()
    {
        const double storedHeight = 1_000_000;
        var (prepared, stored) = CarriedAt(placement => placement with { Spin = new FamilyAngleTurn(SpinLabel, 0.5, 1, 2, 1) });
        var model = prepared.Model!;
        prepared = prepared with
        {
            Model = model with
            {
                Variables = [.. model.Variables.Select((variable, i) => i >= 2 ? variable with { Stored = storedHeight } : variable)],
                Equations = [.. model.Equations.Select((equation, i) => i == 1 ? equation with { Constant = storedHeight } : equation)],
            },
        };
        stored.OuterVertices!.Clear();
        stored.OuterVertices.AddRange([[0, 0, storedHeight], [1, 0, storedHeight], [1, 0.015625, storedHeight + 0.015625], [0, 0.015625, storedHeight + 0.015625]]);

        var codes = AssertSame(prepared, [(Height, 1), (Width, 1), (Visible, 1), (SpinLabel, 1.5)]);
        Assert.Equal([""], codes);
    }

    // The same for a mirrored stand that turns about the second axis, the other way: the corners and the page agree with the loaded
    // family stood in the turned stand.
    [SkippableFact]
    public void AMirroredInstanceTakenFromTheFileThatTurnsAboutTheSecondAxisIsTurnedAsInCSharp()
    {
        double[][] mirrored = [[1, 0, 0], [0, -1, 0], [0, 0, 1]];
        var (prepared, _) = CarriedAt(placement => placement with { Spin = new FamilyAngleTurn(SpinLabel, 0.5, 2, 0, -1) }, mirrored);

        var codes = AssertSame(prepared, [(Height, 3), (Width, 1), (Visible, 1), (SpinLabel, 1.2)], [(Height, 1), (Width, 1), (Visible, 1), (SpinLabel, 0.2)]);

        Assert.Equal(["", ""], codes);
        double[][] basis = FamilyBasisTurn.About(mirrored, 2, 0, -(1.2 - 0.5));
        var expected = FamilyNested.Place(basis, [0, 0, 3], [0, 0, 1], [[0, 0, 0], [1, 0, 0], [1, 1, 0], [0, 1, 0]], null).OuterVertices!;
        var drawn = Corners(prepared, [(Height, 3), (Width, 1), (Visible, 1), (SpinLabel, 1.2)]);
        Assert.Equal(4, drawn.Count);
        Assert.All(expected, corner => Assert.Contains(drawn, point => Enumerable.Range(0, 3).All(k => Math.Abs(point[k] - corner[k]) <= 1e-9)));
    }

    // An instance on a cap of a revolution turns with the angle the type gives the revolution.
    [SkippableFact]
    public void AnInstanceTakenFromTheFileThatARevolutionCapTurnsIsTurnedAsInCSharp()
    {
        var (prepared, _) = CarriedAt(placement => placement with { Turn = new FamilyStandTurn(5, null, 0, SpinLabel, 1, true, 1, 2, 1) });

        var codes = AssertSame(prepared, [(Height, 1), (Width, 1), (Visible, 1), (SpinLabel, 1)],
            [(Height, 1), (Width, 1), (Visible, 1), (SpinLabel, 2.5)], [(Height, 1), (Width, 1), (Visible, 1), (SpinLabel, 7)],
            [(Height, 1), (Width, 1), (Visible, 1)]);

        Assert.Equal(["", "", "unsupported-construct", "underdetermined"], codes);
        double[][] basis = FamilyBasisTurn.About([[1, 0, 0], [0, 1, 0], [0, 0, 1]], 1, 2, 1.5);
        var expected = FamilyNested.Place(basis, [0, 0, 1], [0, 0, 1], [[0, 0, 0], [1, 0, 0], [1, 1, 0], [0, 1, 0]], null).OuterVertices!;
        var drawn = Corners(prepared, [(Height, 1), (Width, 1), (Visible, 1), (SpinLabel, 2.5)]);
        Assert.All(expected, corner => Assert.Contains(drawn, point => Enumerable.Range(0, 3).All(k => Math.Abs(point[k] - corner[k]) <= 1e-9)));
    }

    // A stand that is no rotation of the one the file stores carries no rigid motion: the type is refused, in C# and in the page.
    [SkippableFact]
    public void AnInstanceTakenFromTheFileThatStandsInNoRotationIsRefusedAsInCSharp()
    {
        var (prepared, _) = CarriedAt(placement => placement with { Spin = new FamilyAngleTurn(SpinLabel, Math.PI / 4, 1, 2, 1) },
            [[2, 0, 0], [0, 1, 0], [0, 0, 1]]);

        var codes = AssertSame(prepared, [(Height, 1), (Width, 1), (Visible, 1), (SpinLabel, 1.2)]);

        Assert.Equal(["unsupported-construct"], codes);
    }

    // Two instances of one family stand turned differently, each as its own angle: each is its own stored shape turned.
    [SkippableFact]
    public void TwoInstancesTakenFromTheFileThatTurnDifferentlyAreTurnedEachAsInCSharp()
    {
        const long otherLabel = 411;
        var (one, _) = CarriedAt(placement => placement with { Spin = new FamilyAngleTurn(SpinLabel, 0.2, 1, 2, 1) });
        var model = one.Model!;
        var second = model.Placements[0] with { ElementId = 81, Spin = new FamilyAngleTurn(otherLabel, 0.2, 1, 2, -1) };
        var prepared = one with
        {
            Model = model with { Placements = [model.Placements[0], second] },
            Elements = [80, 81],
            Carried = new Dictionary<int, CarriedInstance>(one.Carried!)
            {
                [81] = one.Carried![80],
            },
        };

        var codes = AssertSame(prepared, [(Height, 1), (Width, 1), (Visible, 1), (SpinLabel, 0.9), (otherLabel, 0.5)]);

        Assert.Equal([""], codes);
        var shape = ElementMeshes.ComputeShape(prepared, null, new Dictionary<long, double>
            { [Height] = 1, [Width] = 1, [Visible] = 1, [SpinLabel] = 0.9, [otherLabel] = 0.5 }, MaterialOf, 0);
        var heights = shape.Elements!.Select(element => element.Meshes.SelectMany(mesh => Enumerable.Range(0, mesh.Positions.Length / 3)
            .Select(i => mesh.Positions[3 * i + 2])).Max()).ToList();
        Assert.Equal(2, heights.Count);
        Assert.True(Math.Abs(heights[0] - heights[1]) > 0.1, "the two instances are turned the same");
    }

    // A label that turns the instance and is also a number the loaded family takes is no turn of the stored shape where it changes:
    // the shape would change as well, which is not stored. Only the types that give it the stored number are taken.
    [SkippableFact]
    public void ALabelThatTurnsAnInstanceTakenFromTheFileAndIsAlsoItsInputIsRefusedWhereItChangesAsInCSharp()
    {
        var (prepared, _) = CarriedAt(placement => placement with { Spin = new FamilyAngleTurn(SpinLabel, Math.PI / 4, 1, 2, 1) }, labelInput: Math.PI / 4);

        var codes = AssertSame(prepared, [(Height, 1), (Width, 1), (Visible, 1), (SpinLabel, Math.PI / 4)],
            [(Height, 3), (Width, 1), (Visible, 1), (SpinLabel, Math.PI / 4)], [(Height, 1), (Width, 1), (Visible, 1), (SpinLabel, 1.2)]);

        Assert.Equal(["", "", "unsupported-construct"], codes);
    }
}
