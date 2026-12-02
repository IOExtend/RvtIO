using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>A reference line in a sketch of its own, whose dimensions reach only planes that stay where they are (a level, a
/// pinned plane, a centre plane) and lines like it, shapes nothing: no form of the family and no plane that moves is held to it,
/// whatever the sketch holds of it. It is the line a work plane is drawn through, for something that is not shown.</summary>
public class FamilyReferenceLineTests
{
    private const int Line = 70, Sketch = 71, Level = 7, Centre = 1, Top = 8, AngleParameter = 102;

    // The angle between the line and `with`, held by the label `parameter` (-1 for none) at 0, the angle the line has in the file.
    private static FamilyAngularDimension Angle(int with, long parameter = AngleParameter) =>
        new(74, [new(Line, 0, -1), new(with, 0, -1)], parameter, 0, 12, 0, false);

    // The line along x, on the level and 1 from the centre plane, in a sketch with a constraint nothing here reads; a dimension
    // holds it to `to` along z; an angular dimension (not a relation this reads) measures it to the plane `angleTo`.
    private static FamilyRecords WithLine(int to, int angleTo) => SyntheticFamily.Leaf() with
    {
        Lines = [.. SyntheticFamily.Leaf().Lines, new(Line, Sketch, true, [0, 0, 0], [1, 0, 0])],
        Constraints = [.. SyntheticFamily.Leaf().Constraints, new(Sketch, "VarSketchDistConstrObj")],
        Dimensions = [.. SyntheticFamily.Leaf().Dimensions, SyntheticFamily.Alignment(72, 2, (to, 0, -1), (Line, 0, 0))],
        Referrers =
        [
            .. SyntheticFamily.Leaf().Referrers,
            new(72, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Line),
            new(73, "SketchPlane", "GeomOnPlaneRef.GeomRef.m_elemId", Line),
            new(74, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", Line),
            new(74, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", angleTo),
            new(74, "AngularDim", "SketchMembership.GroupMembership.m_groupId", Sketch),
        ],
        AngularDimensions = [Angle(angleTo)],
    };

    private static void AssertRefused(FamilyRecords records, string code, string detail)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);

        Assert.Null(model);
        Assert.Equal(code, refusal!.Code);
        Assert.Contains(detail, refusal.Detail);
    }

    [Fact]
    public void AReferenceLineHeldOnlyToAPlaneThatStaysMovesNothing()
    {
        var (model, refusal) = FamilyModelBuilder.Build(WithLine(Level, Centre));

        Assert.Null(refusal);
        var solution = FamilySolver.Solve(model!, new Dictionary<long, double> { [100] = 3, [101] = 5, [AngleParameter] = 0 });
        Assert.Null(solution.Refusal);
        Assert.Equal(5, solution.Positions![model!.Extrusions.Single().End], 1e-9);
    }

    // The line stays as the file has it, so a label of its angle can only have the angle the file has: another value in some
    // type is a line that turns, which the model does not follow.
    [Fact]
    public void AnAngleLabelledByAParameterMustHoldTheStoredAngleInEveryType()
    {
        var (model, refusal) = FamilyModelBuilder.Build(WithLine(Level, Centre));

        Assert.Null(refusal);
        var solution = FamilySolver.Solve(model!, new Dictionary<long, double> { [100] = 3, [101] = 5, [AngleParameter] = 0.5 });
        Assert.Null(solution.Positions);
        Assert.Equal("inconsistent", solution.Refusal!.Code);
        Assert.Equal("74", solution.Refusal.Detail);
    }

    [Fact]
    public void AnAngleWithoutALabelHoldsNothing()
    {
        var records = WithLine(Level, Centre) with { AngularDimensions = [Angle(Centre, -1)] };

        var (model, refusal) = FamilyModelBuilder.Build(records);

        Assert.Null(refusal);
        Assert.Null(FamilySolver.Solve(model!, new Dictionary<long, double> { [100] = 3, [101] = 5 }).Refusal);
    }

    // The records say an angle is there, and nothing says what it measures.
    [Fact]
    public void AnAngleThatIsNotReadIsRefused() =>
        AssertRefused(WithLine(Level, Centre) with { AngularDimensions = [] }, "unrecognized-reference", "AngularDim 74");

    // The top of the box moves with the height: a line held to it is held to a form.
    [Fact]
    public void AReferenceLineHeldToAPlaneThatMovesIsNotApart() =>
        AssertRefused(WithLine(Top, Centre), "unrecognized-reference", "VarSketchDistConstrObj of sketch 71");

    // An angle to a plane that moves turns the line with it: the line is held to a form.
    [Fact]
    public void AnAngleToAPlaneThatMovesIsNotApart() =>
        AssertRefused(WithLine(Level, Top), "unrecognized-reference", "VarSketchDistConstrObj of sketch 71");

    // A dimension with a label ties the line to the plane by a parameter: the line moves with it, so it is held to a form.
    [Fact]
    public void ALineWhoseDimensionIsLabelledIsNotApart() =>
        AssertRefused(WithLine(Level, Centre).Without(72)
            .Add(SyntheticFamily.Linear(72, 2, 12, [(Level, 0, -1), (Line, 0, 0)], [0], [100], [0.5])),
            "unrecognized-reference", "VarSketchDistConstrObj of sketch 71");

    // A work plane drawn through the line, and what stands on it: the line stays, so what stands on it stays where it stood
    // from the line, in every type.
    private static readonly double[][] Identity = [[1, 0, 0], [0, 1, 0], [0, 0, 1]];

    private static FamilyRecords WithInstanceOnTheLine(int to) => WithLine(to, Centre) with
    {
        Instances = [new FamilyInstanceRecord(60, 61, 61, [0.5, 0, 0.25], Identity, 73, new FamilyReference(Line, 0, -1), [0, 0, 1],
            Shown: true)],
        Symbols = [new FamilySymbolRecord(61, 999, [], new Dictionary<int, FamilyLocalPlane>())],
    };

    [Fact]
    public void AnInstanceOnAPlaneThroughALineThatStaysStandsWhereItStood()
    {
        var (model, refusal) = FamilyModelBuilder.Build(WithInstanceOnTheLine(Level));

        Assert.Null(refusal);
        var placement = Assert.Single(model!.Placements);
        foreach (double height in new[] { 2.0, 7.0 })
        {
            var solution = FamilySolver.Solve(model, new Dictionary<long, double> { [100] = 3, [101] = height, [AngleParameter] = 0 });
            Assert.Null(solution.Refusal);
            Assert.Equal(0.25, solution.Positions![placement.Origin[2]], 1e-9);
            Assert.Equal(0.5, solution.Positions![placement.Origin[0]], 1e-9);
        }
    }

    // A line held to the top of the box moves with it, and the instance on a plane through the line would move too.
    [Fact]
    public void AnInstanceOnAPlaneThroughALineThatMovesIsRefused() =>
        AssertRefused(WithInstanceOnTheLine(Top), "unrecognized-reference", "VarSketchDistConstrObj of sketch 71");

    // The valve draws a work plane through a reference line and holds the line's angle to a plane by a label.
    [SkippableFact]
    public void TheAngleOfTheValveIsReadFromTheFile()
    {
        var records = RvtDocument.Open(TestFiles.FindRelative("families/aquafix-valve.rfa"),
            new RvtReaderOptions { R22Layout = true }).RawData.Family!.Records!;

        var angle = Assert.Single(records.AngularDimensions!);
        Assert.Equal(10164402, angle.Id);
        Assert.Equal([new FamilyReference(10164399, 0, -1), new FamilyReference(10163781, 0, -1)], angle.References);
        Assert.NotEqual(-1, angle.ParameterId);
        Assert.Equal(0, angle.Value);
        Assert.False(angle.Driven);
    }

    // A line of the profile of a form is a line of the model, whatever else it is held to.
    [Fact]
    public void ALineOfAProfileIsNotApart()
    {
        var records = SyntheticFamily.Leaf() with
        {
            Constraints = [.. SyntheticFamily.Leaf().Constraints, new(40, "VarSketchDistConstrObj")],
            Dimensions = [.. SyntheticFamily.Leaf().Dimensions, SyntheticFamily.Alignment(72, 2, (Level, 0, -1), (41, 0, 0))],
        };
        AssertRefused(records, "unrecognized-reference", "VarSketchDistConstrObj of sketch 40");
    }
}
