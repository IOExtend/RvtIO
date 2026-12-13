using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>A family loaded into a family and placed in it is a record of the host that names its symbol, its place and its
/// stand (a transform), and a record of the symbol that names the family it is of, the host parameters its parameters follow and
/// its reference planes by tag. The four flanges of the valve are read from those.</summary>
public class NestedInstanceRecordTests
{
    private const double Millimetre = 1 / 304.8;

    private static FamilyRecords Records() =>
        RvtDocument.Open(TestFiles.FindRelative("families/gate-valve.rfa"), new RvtReaderOptions { R22Layout = true })
            .RawData.Family!.Records!;

    // «Ду=80» is the type the valve was saved at: its flanges stand at x = ±90 mm.
    [SkippableFact]
    public void TheFourFlangesOfTheValveAreReadWithTheirSymbolsAndTheirStand()
    {
        var instances = Records().Instances!;

        Assert.Equal([10164284, 10164292, 10164298, 10164299], instances.Select(item => item.Id).Where(id => id != 10164406).Order());
        var din = instances.Single(item => item.Id == 10164284);
        Assert.Equal(10164390, din.MasterSymbolId);
        Assert.Equal(10164818, din.SymbolId);
        AssertNear([90 * Millimetre, 0, 0], din.Origin);
        AssertNear([1, 0, 0], din.Basis[0]);
        AssertNear([0, 1, 0], din.Basis[1]);
        AssertNear([0, 0, 1], din.Basis[2]);

        // The other flange of the pair faces the other way: it is turned half a turn about the vertical axis.
        var turned = instances.Single(item => item.Id == 10164292);
        AssertNear([-90 * Millimetre, 0, 0], turned.Origin);
        AssertNear([-1, 0, 0], turned.Basis[0]);
        AssertNear([0, -1, 0], turned.Basis[1]);
        AssertNear([0, 0, 1], turned.Basis[2]);

        var plain = instances.Single(item => item.Id == 10164298);
        Assert.Equal(10164382, plain.MasterSymbolId);
        Assert.Equal(10164382, plain.SymbolId);
    }

    // The two flanges of the first pair stand on a work plane that follows the level; the others stand on nothing. The valve shows
    // the four, and the instance that parks a fifth is not shown.
    [SkippableFact]
    public void AnInstanceNamesTheWorkPlaneItStandsOnAndWhetherItIsShown()
    {
        var instances = Records().Instances!;

        var din = instances.Single(item => item.Id == 10164284);
        Assert.Equal(10164276, din.HostId);
        Assert.Equal(new FamilyReference(10163755, -1, -1), din.Host);
        AssertNear([0, 0, 1], din.HostNormal!);
        var plain = instances.Single(item => item.Id == 10164298);
        Assert.Equal(-1, plain.HostId);
        Assert.Null(plain.Host);
        Assert.Equal([10164284, 10164292, 10164298, 10164299], instances.Where(item => item.Shown).Select(item => item.Id).Order());
        Assert.False(instances.Single(item => item.Id == 10164406).Shown);
    }

    // The symbol of a flange of the second pair: the family it is of, the three parameters of that family that follow
    // parameters of the valve (D, D2 and r), and its reference planes, the one at the back of the flange (tag 1) at x = 0.
    [SkippableFact]
    public void TheSymbolOfAFlangeIsReadWithItsFamilyItsAssociationsAndItsPlanes()
    {
        var symbol = Assert.Single(Records().Symbols!, item => item.Id == 10164382);

        Assert.Equal(10164490, symbol.FamilyId);
        Assert.Equal([(10164376L, 10164278L), (10164377L, 10164279L), (10164381L, 10164485L)],
            symbol.Associations.Select(a => (a.ElementPropertyId, a.FamilyParameterId)).Order());
        var back = symbol.Planes[1];
        Assert.Equal(0, back.Origin[0], 1e-9);
        AssertNear([1, 0, 0], back.Normal);
        Assert.Equal(20 * Millimetre, symbol.Planes[2].Origin[0], 1e-9);
    }

    // The master symbol of the two flanges of the first pair belongs to no family of the valve (it names none), yet it is read.
    [SkippableFact]
    public void ASymbolThatBelongsToNoFamilyOfTheValveIsReadToo()
    {
        var symbol = Assert.Single(Records().Symbols!, item => item.Id == 10164390);

        Assert.Equal(10164755, symbol.FamilyId);
        Assert.Equal(1, symbol.Planes[1].Normal[0], 1e-9);
    }

    // What is read is no longer reported as content the family cannot compute.
    [SkippableFact]
    public void TheFlangesAreNoLongerReportedAsUnsupported()
    {
        Assert.DoesNotContain(Records().UnsupportedContent, entry => entry.StartsWith("FamilyInstance "));
    }

    // Families whose nested instances stand on work planes with a turned frame, whose third row is not its third column: each
    // instance is read, standing with its third axis along the normal of its plane, the third column.
    [SkippableFact]
    public void AnInstanceOnAWorkPlaneWithATurnedFrameStandsWithItsThirdAxisAlongTheNormalOfThePlane()
    {
        var records = RvtDocument.Open(TestFiles.FindRelative("families/nested-face-on-turned-work-plane.rfa"),
            new RvtReaderOptions { R22Layout = true }).RawData.Family!.Records!;

        Assert.DoesNotContain(records.UnsupportedContent, entry => entry.StartsWith("frame of work plane", StringComparison.Ordinal));
        var standing = records.Instances!.Where(instance => instance.HostNormal != null).ToList();
        Assert.NotEmpty(standing);
        Assert.All(standing, instance =>
            Assert.Equal(1, Math.Abs(Enumerable.Range(0, 3).Sum(i => instance.HostNormal![i] * instance.Basis[2][i])), 1e-9));
    }

    // What a dimension measures to of a nested instance that is no reference plane of its symbol is a planar face of the shape the
    // file stores for the symbol, or a reference line of it: the first family measures to faces, the second to a line.
    [SkippableTheory]
    [InlineData("families/nested-face-on-turned-work-plane.rfa", true)]
    [InlineData("families/nested-reference-line.rfa", false)]
    public void ATagOfANestedInstanceThatIsNoPlaneIsAFaceOrALineOfItsSymbol(string file, bool face)
    {
        var records = RvtDocument.Open(TestFiles.FindRelative(file), new RvtReaderOptions { R22Layout = true }).RawData.Family!.Records!;
        var instances = records.Instances!.ToDictionary(instance => instance.Id);
        var symbols = records.Symbols!.ToDictionary(symbol => symbol.Id);

        var measured = records.Dimensions.SelectMany(dimension => dimension.References)
            .Where(reference => instances.ContainsKey(reference.ElementId) && reference.SubTag == -1)
            .Select(reference => (Symbol: symbols[instances[reference.ElementId].SymbolId], Tag: reference.GeometryTag))
            .Where(item => !item.Symbol.Planes.ContainsKey(item.Tag)).ToList();
        Assert.NotEmpty(measured);
        Assert.All(measured, item => Assert.True(item.Symbol.Faces.ContainsKey(item.Tag) || item.Symbol.Lines.ContainsKey(item.Tag)));
        Assert.Contains(measured, item => face ? item.Symbol.Faces.ContainsKey(item.Tag) : item.Symbol.Lines.ContainsKey(item.Tag));
    }

    private static void AssertNear(double[] expected, double[] actual)
    {
        Assert.Equal(expected.Length, actual.Length);
        for (int i = 0; i < expected.Length; i++) Assert.Equal(expected[i], actual[i], 1e-9);
    }
}
