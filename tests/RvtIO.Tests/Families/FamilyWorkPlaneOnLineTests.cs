using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>A loaded family stands on a work plane through a reference line of a sketch that follows the planes of the box: the
/// line moves with the width, so the instance may not stay where the file has it.</summary>
public class FamilyWorkPlaneOnLineTests
{
    private const int Sketch = 60, Line = 61, SketchPlane = 62, WorkPlane = 90, Instance = 91, Symbol = 92;
    private const string Ends = "GeomSegInPlaneRef.GeomRef.m_elemId";

    private static FamilyRecords Records(bool constrained)
    {
        var leaf = SyntheticFamily.Leaf();
        var records = leaf with
        {
            Lines = [.. leaf.Lines, new(Line, Sketch, true, [-1.5, 0, 0], [1.5, 0, 0])],
            Dimensions =
            [
                .. leaf.Dimensions,
                SyntheticFamily.Alignment(70, 0, (3, 0, -1), (Line, 0, 1)), SyntheticFamily.Alignment(71, 1, (4, 0, -1), (Line, 0, 0)),
                SyntheticFamily.Linear(72, 0, 12, [(Line, 0, 0), (Line, 0, 1)], [1], [-1], [3]),
            ],
            SketchPlanes = new Dictionary<int, FamilySketchPlane> { [Sketch] = new([0, 0, 1], new(7, -1, -1)) },
            Referrers =
            [
                .. leaf.Referrers,
                new(70, "Alignment", Ends, 3), new(70, "Alignment", Ends, Line), new(71, "Alignment", Ends, 4), new(71, "Alignment", Ends, Line),
                new(72, "LinearDimString", Ends, Line),
                new(SketchPlane, "SketchPlane", "OnDatumPlaneRef.OneElementMovablePlaneRef.m_datumPlaneId", 7),
                new(SketchPlane, "SketchPlane", "SketchPlane.m_userId", Sketch),
                new(Line, "CurveElem", "CurveElem.m_sketchPlaneId", SketchPlane),
                new(Sketch, "VarSketch", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", Line),
                // The work plane stands on the end of the line; the instance stands on the work plane.
                new(WorkPlane, "SketchPlane", Ends, Line),
                new(Instance, "FamilyInstance", "InsertableInst.m_hostId", WorkPlane),
            ],
            Instances =
            [
                new FamilyInstanceRecord(Instance, Symbol, Symbol, [1.5, 0.25, 0.5], [[1, 0, 0], [0, 1, 0], [0, 0, 1]], WorkPlane, new(Line, 0, 1), [1, 0, 0], Shown: true),
            ],
            Symbols = [new(Symbol, 999, [], new Dictionary<int, FamilyLocalPlane> { [1] = new([0, 0, 0], [1, 0, 0]) })],
        };
        return constrained
            ? records with { Constraints = [.. records.Constraints, new(Sketch, "VarSketchHorVerConstrObj")] }
            : records;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnInstanceOnAWorkPlaneThroughALineOfASketchIsMovedOrRefused(bool constrained)
    {
        var (model, refusal) = FamilyModelBuilder.Build(Records(constrained));
        Assert.True(model != null, $"refused {refusal?.Code}: {refusal?.Detail}"); // the width case is read
        var origin = Assert.Single(model.Placements).Origin[0];
        double At(double width) => FamilySolver.Solve(model, new Dictionary<long, double> { [100] = width, [101] = 2 }) is { Refusal: null } s
            ? s.Positions![origin] : double.NaN;
        Assert.True(Math.Abs(At(5) - 2.5) < 1e-9, $"stays at {At(5)}; width 3 gives {At(3)}");
    }

    // The same line, held apart: it follows the centre planes only, and its sketch is drawn on the top plane, which the height moves.
    private static FamilyRecords Apart(bool apart = true)
    {
        var records = Records(false);
        return records with
        {
            Lines = [.. records.Lines.Where(line => line.Id != Line), new(Line, Sketch, true, apart ? [-1.5, 0, 2] : [0, 0, 2], apart ? [0, 0, 2] : [1.5, 0, 2])],
            Dimensions =
            [
                .. records.Dimensions.Where(d => d.Id is not (70 or 71 or 72)),
                SyntheticFamily.Alignment(70, 0, (apart ? 1 : 3, 0, -1), (Line, 0, 1)), SyntheticFamily.Alignment(71, 1, (4, 0, -1), (Line, 0, 0)),
                SyntheticFamily.Linear(72, 0, 12, [(Line, 0, 0), (Line, 0, 1)], [1], [-1], [1.5]),
            ],
            SketchPlanes = new Dictionary<int, FamilySketchPlane> { [Sketch] = new([0, 0, 1], new(8, -1, -1)) },
            Instances = [records.Instances[0] with { Origin = [0, 0.25, 2], Host = new(Line, 0, 1), HostNormal = [0, 0, 1] }],
        };
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnInstanceOnAWorkPlaneThroughALineFollowsTheSketchPlane(bool apart)
    {
        var (model, refusal) = FamilyModelBuilder.Build(Apart(apart));
        if (model == null) { Assert.Equal("unsupported-construct", refusal!.Code); return; } // a refusal is no wrong shape
        var origin = Assert.Single(model.Placements).Origin[2];
        double At(double height) => FamilySolver.Solve(model, new Dictionary<long, double> { [100] = 3, [101] = height }) is { Refusal: null } s
            ? s.Positions![origin] : double.NaN;
        Assert.True(Math.Abs(At(4) - 4) < 1e-9, $"stays at {At(4)}; height 2 gives {At(2)}");
    }

    // The top of the box is aligned to the reference line itself, whose sketch is drawn on the top plane: the line is where that plane
    // is, so the top follows the height as it does when it is aligned to the plane. A refusal is no wrong shape.
    [Fact]
    public void ACapAlignedToALineOfAMovingSketchPlaneFollowsThatPlaneOrIsRefused()
    {
        var records = Apart();
        records = records with
        {
            Dimensions = [.. records.Dimensions.Where(d => d.Id != 34), SyntheticFamily.Alignment(34, 2, (Line, 0, -1), (SyntheticFamily.Extrusion, 0, -1))],
        };
        var (model, refusal) = FamilyModelBuilder.Build(records);
        if (model == null) { Assert.Equal("unsupported-construct", refusal!.Code); return; } // a refusal is no wrong shape
        var top = model.Extrusions.Single().End;
        double At(double height) => FamilySolver.Solve(model, new Dictionary<long, double> { [100] = 3, [101] = height }) is { Refusal: null } s
            ? s.Positions![top] : double.NaN;
        Assert.True(double.IsNaN(At(4)) || Math.Abs(At(4) - 4) < 1e-9, $"stays at {At(4)}; height 2 gives {At(2)}");
    }
}
