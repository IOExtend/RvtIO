using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>A guide moves nothing that an arc rests on: the radii are chosen, as stored or by the fit of radii, among the many
/// solutions the relations allow, and a guide has to be met by the one chosen.</summary>
public class FamilyGuideFitTests
{
    private const long Label = 7001, Width = 100, Height = 101, Diameter = 102;

    /// <summary>A radius <c>r + f = label</c> that a free coordinate <c>f</c> leaves free: where the stored coordinate would give a
    /// radius below zero the fit moves it. A guide holds <c>f = 5</c>.</summary>
    private static FamilyModel FitRadius(double guide = 5) => new(
        [new(3, false), new(0, false), new(0, true), new(0, true), new(3, false), new(5, false)],
        [new([new(4, 1), new(5, 1)], Label, 1, 0, 60)], [])
    {
        ArcEnds = [new(0, 1, 2, 3, 4, 0.0, 80)],
        Guides = [new([new(5, 1)], null, 1, guide, 99)],
    };

    /// <summary>Three reference arcs whose radii share the width, and a 45 degree guide line from the top of the first to the top
    /// of the second, which holds the second radius at twice the first.</summary>
    private static FamilyRecords ChainWithGuide()
    {
        int[] ids = [166, 167, 168];
        var chain = SyntheticArcs.Disc();
        double x = 0;
        for (int i = 0; i < ids.Length; i++)
        {
            int id = ids[i];
            double radius = (i + 1) * 0.25;
            chain = chain with
            {
                Lines = [.. chain.Lines, SyntheticArcs.Arc(id, 160, [x, 0, 0], radius, 0, Math.PI / 2)],
                Constraints = [.. chain.Constraints, new(160, "VarSketchArcEndAngleConstrObj")],
                ArcEndAngles = [.. chain.ArcEndAngles!, new(160, id, 0)],
                AngularDimensions = [.. chain.AngularDimensions ?? [],
                    new(180 + i, [new(id, 0, 0), new(id, 0, 1)], -1, Math.PI / 2, 12, 1, false)],
                Dimensions = [.. chain.Dimensions,
                    SyntheticFamily.Alignment(190 + i, 0, i == 0 ? (1, 0, -1) : (ids[i - 1], 0, 0), (id, 1, -1)),
                    SyntheticFamily.Alignment(200 + i, 1, (4, 0, -1), (id, 1, -1))],
            };
            x += radius;
        }
        const int guide = 170;
        var c = chain.Add(SyntheticFamily.Linear(210, 0, 8, [(1, 0, -1), (ids[2], 0, 0)], [0], [Width], [x]));
        return c with
        {
            Lines = [.. c.Lines, new(guide, 160, true, [0, 0.25, 0], [0.25, 0.5, 0])],
            Dimensions =
            [
                .. c.Dimensions,
                SyntheticFamily.Alignment(220, 0, (ids[0], 0, 1), (guide, 0, 0)), SyntheticFamily.Alignment(221, 0, (ids[1], 0, 1), (guide, 0, 1)),
                SyntheticFamily.Alignment(222, 1, (ids[0], 0, 1), (guide, 0, 0)), SyntheticFamily.Alignment(223, 1, (ids[1], 0, 1), (guide, 0, 1)),
            ],
            AngularDimensions = [.. c.AngularDimensions!, new(230, [new(4, 0, -1), new(guide, 0, -1)], -1, Math.PI / 4, 12, FamilyRules.LockedSegmentFlag, false)],
            Referrers =
            [
                .. c.Referrers,
                .. new[] { 220, 221, 222, 223 }.Select(id => new FamilyReferrer(id, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", guide)),
                new(230, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", guide),
                new(160, "VarSketch", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", guide),
            ],
        };
    }

    [Fact]
    public void AGuideThatHoldsACoordinateTheFitMovesRefusesTheType()
    {
        var model = FitRadius();
        Assert.Null(FamilySolver.Solve(model, new Dictionary<long, double> { [Label] = 8 }).Refusal);

        var refusal = FamilySolver.Solve(model, new Dictionary<long, double> { [Label] = 3 }).Refusal;

        Assert.Equal(("inconsistent", "99"), (refusal?.Code, refusal?.Detail));
    }

    // The stored coordinate leaves the radius positive, so that nothing is fitted; the guide would move it with a plane.
    internal static FamilyModel RadiusOnAGuidedCoordinate() => new(
        [new(3, false), new(0, false), new(0, true), new(0, true), new(3, false), new(5, false), new(5, false)],
        [new([new(4, 1), new(5, 1)], Label, 1, 0, 60), new([new(6, 1)], Width, 1, 0, 61)], [])
    {
        ArcEnds = [new(0, 1, 2, 3, 4, 0.0, 80)],
        Guides = [new([new(5, 1), new(6, -1)], null, 1, 0, 99)],
    };

    [Fact]
    public void AGuideThatWouldMoveACoordinateARadiusRestsOnRefusesTheType()
    {
        RvtFamilyRefusal? Refusal(double plane) => FamilySolver.Solve(RadiusOnAGuidedCoordinate(),
            new Dictionary<long, double> { [Label] = 8, [Width] = plane }).Refusal;

        Assert.Null(Refusal(5));
        Assert.Equal(("inconsistent", "99"), (Refusal(7)?.Code, Refusal(7)?.Detail));
    }

    [Fact]
    public void AGuideThatTheFitDoesNotTouchIsStillMetWhereTheFitRuns()
    {
        // The guide holds f = 3 and the fit moves a coordinate it does not rest on.
        var model = new FamilyModel(
            [new(3, false), new(0, false), new(0, true), new(0, true), new(3, false), new(5, false), new(3, false)],
            [new([new(4, 1), new(5, 1)], Label, 1, 0, 60)], [])
        {
            ArcEnds = [new(0, 1, 2, 3, 4, 0.0, 80)],
            Guides = [new([new(6, 1)], null, 1, 3, 99)],
        };

        Assert.Null(FamilySolver.Solve(model, new Dictionary<long, double> { [Label] = 3 }).Refusal);
    }

    [Fact]
    public void AGuideThatTiesRadiiTheFitMovesRefusesTheType()
    {
        var (model, refusal) = FamilyModelBuilder.Build(ChainWithGuide());
        Assert.True(refusal is null, $"{refusal?.Code}: {refusal?.Detail}");
        Assert.Single(model!.Guides);
        double[] Radii(FamilySolution solution) => model.ArcEnds.Where(end => end.SourceElementId is 166 or 167 or 168)
            .Select(end => end.Radius).Distinct().Select(r => solution.Positions![r]).ToArray();
        FamilySolution Solve(double width) => FamilySolver.Solve(model, new Dictionary<long, double>
            { [Height] = 2, [Diameter] = 2, [Width] = width });

        // Where the stored coordinates stand, the guide holds r2 = 2 r1 and the type is built.
        var held = Solve(1.5);
        Assert.Null(held.Refusal);
        Assert.Equal(2 * Radii(held)[0], Radii(held)[1], 1e-9);
        foreach (double width in new[] { 5, 3, 2, 1.6, 1.2, 1, 0.6, 0.5, 0.2 })
        {
            var solution = Solve(width);
            if (solution.Refusal != null) continue;
            Assert.True(Math.Abs(Radii(solution)[1] - 2 * Radii(solution)[0]) <= 1e-6,
                $"width {width}: built with radii {string.Join(", ", Radii(solution))}; the guide holds r2 = 2 r1");
        }
    }

    [Fact]
    public void ThePageAndCSharpAgreeOnAFitOfRadiiBesideAGuide()
    {
        Assert.Equal(["", "inconsistent"], FamilyTypeProgramTests.AssertSame(FamilyTypeProgramTests.Prepared(FitRadius()),
            [(Label, 8)], [(Label, 3)]));
        var chain = FamilyTypeProgramTests.Prepared(FamilyModelBuilder.Build(ChainWithGuide()).Model!);
        (long, double)[] Chain(double w) => [(Height, 2), (Diameter, 2), (Width, w)];
        var codes = FamilyTypeProgramTests.AssertSame(chain, Chain(1.5), Chain(0.6), Chain(0.5), Chain(0.2), Chain(5));
        Assert.Equal("", codes[0]);
        Assert.Contains("inconsistent", codes[1..3]);
    }
}
