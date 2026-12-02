using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>The real valve of the corpus, «Задвижка чугунная клиновая_AquaFix»: a family of 14 types made of revolutions, a
/// ring extrusion, a combination of forms and four nested flanges. What of it is read from the file is pinned here.</summary>
public class AquaFixValveTests
{
    private static FamilyRecords Records() =>
        RvtDocument.Open(TestFiles.FindRelative("families/aquafix-valve.rfa"), new RvtReaderOptions { R22Layout = true })
            .RawData.Family!.Records!;

    // The profile of the body: ten straight lines, one of them slanted, about the vertical line the sketch turns about.
    [SkippableFact]
    public void TheRevolutionOfTheBodyIsReadWithItsSlantedLine()
    {
        var records = Records();

        var revolution = Assert.Single(records.Revolutions!);
        Assert.Equal(10164308, revolution.Id);
        Assert.Equal(10164318, revolution.AxisLineId);
        Assert.Equal(2 * Math.PI, revolution.EndAngle - revolution.StartAngle, 1e-9);
        var loop = Assert.Single(revolution.Loops);
        Assert.Equal(10, loop.Count);
        Assert.Contains(loop, curve => curve.LineId == 10164338);
        Assert.False(records.Lines.Single(line => line.Id == 10164338).IsRevolutionAxis);
        Assert.True(records.Lines.Single(line => line.Id == 10164318).IsRevolutionAxis);
    }

    // The ring of the flange: an outer circle and a hole drawn the other way round, each a closed arc of the sketch that the
    // profile holds as two halves.
    [SkippableFact]
    public void TheRingExtrusionIsReadWithItsHoleAsTwoHalvesOfItsCircle()
    {
        var records = Records();

        var ring = Assert.Single(records.Extrusions, extrusion => extrusion.Id == 10164267);
        Assert.Equal(2, ring.Loops.Count);
        Assert.All(ring.Loops, loop => Assert.Equal(2, loop.Count));
        var circles = ring.Loops.Select(loop => loop
            .Select(key => records.Lines.Single(line => line.Id == ring.ProfileCurves[key].LineId).CircleId).Distinct().Single()).ToList();
        Assert.Equal([10164277, 10164280], circles.Select(circle => circle!.Value));
    }
}
