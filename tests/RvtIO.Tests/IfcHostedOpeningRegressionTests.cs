using System.Globalization;
using RvtIO.Ifc;
using Xunit;

namespace RvtIO.Tests;

/// <summary>Regression for IOExtend/RvtIO#6, incorrect Width quantities of hosted openings. The fixture
/// <c>Fixtures/issue6-hosted-openings.json</c> lists doors and windows hosted in walls of different direction, material and shape,
/// with the instance dimensions that override the ones of their type, and the values each opening must measure (see
/// <c>Fixtures/README.md</c>). The tests write the IFC records and Revit elements the quantity pass reads from the fixture, run the
/// pass and compare. Width, Height and Depth are checked on the IfcOpeningElement in metres, millimetres and feet.</summary>
public class IfcHostedOpeningRegressionTests
{
    private static readonly HostedOpeningFixture Fixture = HostedOpeningFixture.Load();

    private static readonly IfcUnitFamily[] Units = [IfcUnitFamily.Metre, IfcUnitFamily.Millimetre, IfcUnitFamily.Foot];

    private static double Factor(IfcUnitFamily unit) =>
        unit == IfcUnitFamily.Millimetre ? 1000 : unit == IfcUnitFamily.Foot ? 1 / 0.3048 : 1;

    private static TheoryData<string, IfcUnitFamily> Rows(Func<FixtureHost, bool> hostFilter)
    {
        var rows = new TheoryData<string, IfcUnitFamily>();
        foreach (var opening in Fixture.Openings.Where(o => hostFilter(Fixture.HostOf(o))))
            foreach (var unit in Units)
                rows.Add(opening.Id, unit);
        return rows;
    }

    /// <summary>Straight walls that carry an Axis representation: the direction of the wall is stored in its own frame.</summary>
    public static TheoryData<string, IfcUnitFamily> StraightWallsWithAxis() => Rows(h => h.Kind == "straight" && h.AxisRepresentation);

    /// <summary>A straight wall with no Axis representation (a plain IfcWall): its direction is read from the Revit location line.</summary>
    public static TheoryData<string, IfcUnitFamily> StraightWallsWithoutAxis() => Rows(h => h.Kind == "straight" && !h.AxisRepresentation);

    public static TheoryData<string, IfcUnitFamily> CurvedWalls() => Rows(h => h.Kind == "arc");

    public static TheoryData<string> AllOpenings()
    {
        var rows = new TheoryData<string>();
        foreach (var opening in Fixture.Openings) rows.Add(opening.Id);
        return rows;
    }

    /// <summary>The openings a door or window fills.</summary>
    public static TheoryData<string> FilledOpenings()
    {
        var rows = new TheoryData<string>();
        foreach (var opening in Fixture.Openings.Where(o => o.Type is not null)) rows.Add(opening.Id);
        return rows;
    }

    private static FixtureOpening Opening(string id) => Fixture.Openings.Single(o => o.Id == id);

    private static void AssertClose(List<string> mismatches, string name, double expected, Dictionary<string, double> actual, double factor)
    {
        double want = expected * factor;
        if (!actual.TryGetValue(name, out double got)) mismatches.Add($"{name}: expected {want:R}, none written");
        else if (Math.Abs(got - want) > 1e-9 * Math.Max(1, Math.Abs(want)))
            mismatches.Add(string.Create(CultureInfo.InvariantCulture, $"{name}: expected {want:R}, got {got:R}"));
    }

    /// <summary>The quantities of the IfcOpeningElement of one opening after the quantity pass, in the unit of the output; every
    /// side that differs from the modelling inputs is reported together.</summary>
    private static void AssertOpeningQuantities(string id, IfcUnitFamily unit)
    {
        var opening = Opening(id);
        var model = new HostedOpeningModel(Fixture);
        model.ApplyQuantities();
        model.Writer.RewriteArguments(IfcLengthUnit.Converter(unit, exactQuantities: true));

        var actual = model.LengthQuantities(model.OpeningEntity[id]);
        double factor = Factor(unit);
        var mismatches = new List<string>();
        AssertClose(mismatches, "Width", opening.Expected.Width, actual, factor);
        AssertClose(mismatches, "Height", opening.Expected.Height, actual, factor);
        AssertClose(mismatches, "Depth", opening.Expected.Depth, actual, factor);
        Assert.True(mismatches.Count == 0, $"{id} ({unit}): {string.Join("; ", mismatches)} [{opening.Expected.Basis}]");
    }

    [Theory]
    [MemberData(nameof(StraightWallsWithAxis))]
    public void StraightWallWithAxis_OpeningQuantitiesMatchTheModellingInputs(string id, IfcUnitFamily unit) =>
        AssertOpeningQuantities(id, unit);

    [Theory]
    [MemberData(nameof(StraightWallsWithoutAxis))]
    public void StraightWallWithoutAxis_OpeningQuantitiesMatchTheModellingInputs(string id, IfcUnitFamily unit) =>
        AssertOpeningQuantities(id, unit);

    [Theory]
    [MemberData(nameof(CurvedWalls))]
    public void CurvedWall_OpeningQuantitiesMatchTheModellingInputs(string id, IfcUnitFamily unit) =>
        AssertOpeningQuantities(id, unit);

    [Theory]
    [MemberData(nameof(FilledOpenings))]
    public void DoorOrWindow_CarriesTheDimensionsOfItsInstanceElseItsType(string id)
    {
        var opening = Opening(id);
        var model = new HostedOpeningModel(Fixture);
        model.ApplyQuantities();

        // (a door whose family holds no dimension has none to carry; its opening is measured from the cut)
        var actual = model.LengthQuantities(model.FillerEntity[id]);
        var mismatches = new List<string>();
        if (opening.Instance?.Width is not null || Fixture.TypeOf(opening)!.Width is not null)
            AssertClose(mismatches, "Width", opening.Expected.Width, actual, 1);
        if (opening.Instance?.Height is not null || Fixture.TypeOf(opening)!.Height is not null)
            AssertClose(mismatches, "Height", opening.Expected.Height, actual, 1);
        Assert.True(mismatches.Count == 0, $"{id}: {string.Join("; ", mismatches)}");
    }

    [Theory]
    [MemberData(nameof(AllOpenings))]
    public void OpeningPlacement_IsKeptAndMatchesTheModellingInputs(string id)
    {
        var opening = Opening(id);
        var model = new HostedOpeningModel(Fixture);
        var before = model.Snapshot();

        model.ApplyQuantities();

        // The pass only adds quantities: no placement, profile, solid, product or relationship is rewritten.
        Assert.Equal(before, model.Snapshot().Take(before.Length));
        var (origin, xAxis) = model.WorldPlacement(model.OpeningPlacement[id]);
        Assert.Equal(opening.Expected.Origin, origin, new Within(1e-5));
        Assert.Equal(opening.Expected.WidthDirection, xAxis, new Within(1e-5));
        // Opening placement: the placement of the door or window is the one of its opening
        if (opening.Type is not null)
            Assert.Contains($",#{model.OpeningPlacement[id]},", model.Find(model.FillerEntity[id]).Args);
    }

    [Theory]
    [MemberData(nameof(AllOpenings))]
    public void TypeAndMaterialAssociations_AreKept(string id)
    {
        var opening = Opening(id);
        var host = Fixture.HostOf(opening);
        var model = new HostedOpeningModel(Fixture);
        var before = model.Snapshot();

        model.ApplyQuantities();

        Assert.Equal(before, model.Snapshot().Take(before.Length));
        var all = model.Snapshot();
        string[] Arguments(int entity) => IfcExporter.SplitStepArguments(model.Find(entity).Args);
        int Id(string reference) => int.Parse(reference[1..], CultureInfo.InvariantCulture);
        string NameOf(int entity, int position) => Arguments(entity)[position].Trim('\'');

        // the door or window is of the type the modeller chose, and the type is made of its material; an opening nothing fills has neither
        string openingReference = "#" + model.OpeningEntity[id];
        if (opening.Type is null)
        {
            Assert.Null(opening.Expected.Type);
            Assert.Null(opening.Expected.Material);
            Assert.DoesNotContain(all, e => e.Type == "IFCRELFILLSELEMENT" && IfcExporter.SplitStepArguments(e.Args)[4] == openingReference);
        }
        else
        {
            var typeRelation = Arguments(all.Single(e => e.Type == "IFCRELDEFINESBYTYPE" && e.Args.Contains($"(#{model.FillerEntity[id]})", StringComparison.Ordinal)).Id);
            int type = Id(typeRelation[5]);
            Assert.Equal(opening.Expected.Type, NameOf(type, 2));
            var typeMaterial = Arguments(all.Single(e => e.Type == "IFCRELASSOCIATESMATERIAL" && e.Args.Contains($"(#{type})", StringComparison.Ordinal)).Id);
            Assert.Equal(opening.Expected.Material, NameOf(Id(typeMaterial[5]), 0));
        }

        // the host is made of its material, in one layer as thick as the wall (the depth of its openings)
        var hostMaterial = Arguments(all.Single(e => e.Type == "IFCRELASSOCIATESMATERIAL" && e.Args.Contains($"(#{model.HostEntity[host.Id]})", StringComparison.Ordinal)).Id);
        int layerSet = Id(Arguments(Id(hostMaterial[5]))[0]);
        int layer = Id(IfcExporter.SplitStepArguments(Arguments(layerSet)[0][1..^1]).Single());
        var layerArguments = Arguments(layer);
        Assert.Equal(opening.Expected.HostMaterial, NameOf(Id(layerArguments[0]), 0));
        Assert.Equal(opening.Expected.Depth, double.Parse(layerArguments[1], CultureInfo.InvariantCulture), 9);
    }

    [Theory]
    [MemberData(nameof(AllOpenings))]
    public void ExpectedValues_FollowFromTheModellingInputs(string id)
    {
        // The expected sides are those of the family instance (its own value, else the one of its type, else of the cut) and the
        // thickness of the wall.
        var opening = Opening(id);
        var type = Fixture.TypeOf(opening);
        Assert.Equal(Fixture.WidthOf(opening), opening.Expected.Width, 9);
        Assert.Equal(Fixture.HeightOf(opening), opening.Expected.Height, 9);
        Assert.Equal(Fixture.HostOf(opening).Thickness, opening.Expected.Depth, 9);
        Assert.Equal(type?.Name, opening.Expected.Type);
        Assert.Equal(type?.Material, opening.Expected.Material);
        Assert.Equal(Fixture.HostOf(opening).Material, opening.Expected.HostMaterial);
        Assert.False(string.IsNullOrWhiteSpace(opening.Expected.Basis));
    }

    [Fact]
    public void Fixture_CoversTheVariationsOfTheIssue()
    {
        var openings = Fixture.Openings;
        Assert.InRange(openings.Count, 6, 14);
        Assert.Equal(openings.Count, openings.Select(o => o.Id).Distinct().Count());
        // different element types and materials, and an opening nothing fills
        var filled = openings.Where(o => o.Type is not null).ToList();
        Assert.Equal(["door", "window"], filled.Select(o => Fixture.TypeOf(o)!.Category).Distinct().Order());
        Assert.True(filled.Select(o => o.Type).Distinct().Count() >= 4);
        Assert.True(openings.Select(o => Fixture.HostOf(o).Material).Distinct().Count() >= 3);
        Assert.True(filled.Select(o => Fixture.TypeOf(o)!.Material).Distinct().Count() >= 3);
        Assert.Contains(openings, o => o.Type is null);
        // rotated, drawn-the-other-way and flipped hosts, with and without the Axis representation, and a curved one
        Assert.Contains(Fixture.Hosts, h => h.Kind == "straight" && h.AxisRepresentation && h.DirectionDegrees % 90 != 0);
        Assert.Contains(Fixture.Hosts, h => h.Kind == "straight" && h.AxisRepresentation && h.DirectionDegrees is > 180 and < 360);
        Assert.Contains(Fixture.Hosts, h => h.Kind == "straight" && !h.AxisRepresentation && h.DirectionDegrees % 90 != 0);
        Assert.Contains(Fixture.Hosts, h => h.Kind == "arc");
        Assert.Contains(openings, o => o.Flipped);
        // the opening definition, instance against type dimensions, and the units they are typed in
        Assert.Equal(["across", "vertical"], openings.Select(o => o.Cutter).Distinct().Order());
        Assert.Contains(openings, o => o.Instance?.Width is not null);
        Assert.Contains(openings, o => o.Instance?.Height is not null);
        Assert.Contains(filled, o => o.Instance is null && Fixture.TypeOf(o)!.Width is not null);
        Assert.Contains(filled, o => Fixture.TypeOf(o)!.Width is null && o.Cut is not null);
        string[] units = [.. openings.SelectMany(o => new[] { o.Instance?.Width, o.Instance?.Height, o.Cut?.Width, o.Cut?.Height })
                .OfType<FixtureLength>().Select(l => l.Unit),
            .. Fixture.Types.SelectMany(t => new[] { t.Width, t.Height }).OfType<FixtureLength>().Select(l => l.Unit)];
        Assert.Equal(["ft", "m", "mm"], units.Distinct().Order());
        // every host carries at least one opening
        Assert.All(Fixture.Hosts, h => Assert.Contains(openings, o => o.Host == h.Id));
    }

    private sealed class Within(double tolerance) : IEqualityComparer<double>
    {
        public bool Equals(double x, double y) => Math.Abs(x - y) <= tolerance;
        public int GetHashCode(double value) => 0;
    }
}
