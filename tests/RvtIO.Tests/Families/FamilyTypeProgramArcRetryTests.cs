using System.Text.Json;
using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

public partial class FamilyTypeProgramTests
{
    private const int FreeCentre = 1, FreeRadius = 2, OtherArc = 52;
    private static readonly int[] ArcCoordinates = [FreeCentre, FreeRadius, 7, 8, 9, 12, 13];

    private static FamilyModel ArcRetryModel(double shift, bool includeOther)
    {
        // The chord grows from 2 to 3 along V while the centre stays at U=0.
        FamilyVariable[] variables =
        [
            new(0, true), new(shift + 1, false), new(Math.Sqrt(10), false),
            new(3, true), new(shift, true), new(3, true), new(shift + 2, false),
            new(10, true), new(4, true), new(1, false),
            new(11, true), new(4, true), new(10, false), new(5, false),
        ];
        const int drivenArc = 51;
        List<FamilyArcEnd> ends = [new(3, 4, 0, 1, 2, null, drivenArc), new(5, 6, 0, 1, 2, null, drivenArc)];
        List<FamilyEquation> equations = [new([new(6, 1), new(4, -1)], Width, 1, 0, 31)];
        void Keep(int arc, int radius, params (int Centre, int End)[] offsets)
        {
            equations.Add(new([new(radius, 1)], null, 1, variables[radius].Stored, arc, IsWeak: true, KeepsShape: true));
            foreach (var (centre, end) in offsets)
                equations.Add(new([new(centre, 1), new(end, -1)], null, 1, variables[centre].Stored - variables[end].Stored,
                    arc, IsWeak: true, KeepsShape: true));
        }
        Keep(drivenArc, 2, (0, 3), (1, 4), (0, 5), (1, 6));
        if (includeOther)
        {
            // Neither coordinate of the far end nor the radius of this independent arc has another driver.
            ends.AddRange([new(10, 11, 7, 8, 9, null, OtherArc), new(12, 13, 7, 8, 9, null, OtherArc)]);
            Keep(OtherArc, 9, (7, 10), (8, 11), (7, 12), (8, 13));
        }
        return new(variables, equations, []) { ArcEnds = ends };
    }

    private static double[] SolveArcRetry(FamilyModel model, bool page, int[] asked)
    {
        var values = new Dictionary<long, double> { [Width] = 3 };
        if (!page)
        {
            var solution = FamilySolver.Solve(model, values, asked: asked);
            Assert.Null(solution.Refusal);
            return Assert.IsType<double[]>(solution.Positions);
        }
        var data = JsonSerializer.Serialize(new
        {
            stored = model.Variables.Select(variable => variable.Stored),
            anchored = model.Variables.Select(variable => variable.Anchored),
            equations = model.Equations.Select(equation => new
            {
                terms = equation.Terms.Select(term => new double[] { term.Variable, term.Coefficient }),
                parameter = equation.ParameterId, sign = equation.Sign, constant = equation.Constant,
                source = equation.SourceElementId, weak = equation.IsWeak, keepsShape = equation.KeepsShape,
            }),
            arcEnds = model.ArcEnds.Select(end => new object?[] { end.U, end.V, end.CenterU, end.CenterV, end.Radius, end.Angle, end.SourceElementId }),
            extrusions = Array.Empty<int>(), revolutions = Array.Empty<int>(), sweeps = Array.Empty<int>(), placements = Array.Empty<int>(),
            asked,
        });
        var answer = RunFaceScript($"console.log(JSON.stringify(solve({data}, new Map([[{Width}, 3]]))));");
        Assert.Null(answer["refusal"]);
        return answer["positions"]!.Deserialize<double[]>()!;
    }

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ResizingAnArcKeepsTheShapeOfAnUnrelatedArc(bool page)
    {
        var positions = SolveArcRetry(ArcRetryModel(0, includeOther: true), page, ArcCoordinates);
        double[] expected = [1.5, Math.Sqrt(11.25), 10, 4, 1, 10, 5];
        Assert.Equal(expected, ArcCoordinates.Select(index => positions[index]));
    }

    [SkippableTheory]
    [InlineData(false, 0)]
    [InlineData(false, 1e8)]
    [InlineData(true, 0)]
    [InlineData(true, 1e8)]
    public void ResizingAnArcUsesTheSameRadiusFarFromTheOrigin(bool page, double shift)
    {
        var positions = SolveArcRetry(ArcRetryModel(shift, includeOther: false), page, [FreeCentre, FreeRadius]);
        Assert.Equal(shift + 1.5, positions[FreeCentre]);
        Assert.Equal(Math.Sqrt(11.25), positions[FreeRadius]);
    }
}
