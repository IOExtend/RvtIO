using System.Globalization;
using RvtIO.Ifc;
using RvtIO.Model;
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
        else if (!double.IsFinite(got) || Math.Abs(got - want) > 1e-9 * Math.Max(1, Math.Abs(want)))
            mismatches.Add(string.Create(CultureInfo.InvariantCulture, $"{name}: expected {want:R}, got {got:R}"));
    }

    /// <summary>The quantities of the IfcOpeningElement of one opening after the quantity pass, in the unit of the output; every
    /// side that differs from the modelling inputs is reported together.</summary>
    private static void AssertOpeningQuantities(string id, IfcUnitFamily unit)
    {
        var opening = Opening(id);
        var model = new HostedOpeningModel(Fixture);
        var before = model.Snapshot();
        model.ApplyQuantities();
        // The quantity pass may add records, but may not rewrite geometry or associations.
        Assert.Equal(before, model.Snapshot().Take(before.Length));
        model.Writer.RewriteArguments(IfcLengthUnit.Converter(unit, exactQuantities: true));

        var actual = model.LengthQuantities(model.OpeningEntity[id]);
        double factor = Factor(unit);
        var mismatches = new List<string>();
        AssertClose(mismatches, "Width", opening.Expected.Width, actual, factor);
        AssertClose(mismatches, "Height", opening.Expected.Height, actual, factor);
        AssertClose(mismatches, "Depth", opening.Expected.Depth, actual, factor);
        Assert.True(mismatches.Count == 0, $"{id} ({unit}): {string.Join("; ", mismatches)} [{opening.Expected.Basis}]");
        AssertOpeningPlacement(model, opening, factor);
        AssertTypeAndMaterialAssociations(model, opening, factor);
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
    [InlineData("arc-door")]
    [InlineData("arc-window")]
    public void CurvedWall_UsesTheCutInsteadOfItsPlacementOriginOrNominalSize(string id)
    {
        var opening = Opening(id);
        var model = new HostedOpeningModel(Fixture, sharedSite: true, reanchorOpening: id);
        // Change the nominal size after writing the cut. The cut and the filler now disagree by design.
        var filler = model.Elements[model.ElementByEntity[model.FillerEntity[id]]];
        filler.Parameters.Insert(0, new Parameter
        {
            Id = -1001301, Value = 2.0, StorageType = StorageType.Double,
            Definition = new Definition { Id = -1001301, Name = "Width" },
        });
        var before = model.Snapshot();
        model.ApplyQuantities();

        Assert.Equal(before, model.Snapshot().Take(before.Length));
        Assert.Equal(2.0 * 0.3048, model.LengthQuantities(model.FillerEntity[id])["Width"], 9);
        var actual = model.LengthQuantities(model.OpeningEntity[id]);
        Assert.Equal(opening.Expected.Width, actual["Width"], 9);
        Assert.Equal(opening.Expected.Height, actual["Height"], 9);
        Assert.Equal(opening.Expected.Depth, actual["Depth"], 9);
    }

    [Fact]
    public void CurvedWall_CounterRotatingAPolygonAndItsPlacementPreservesTheQuantities()
    {
        const string id = "arc-window";
        var aligned = Measure(0);
        var counterRotated = Measure(0.6);
        foreach (var (name, expected) in new[] { ("Width", 3.0), ("Height", 2.0), ("Depth", 1.0) })
        {
            Assert.Equal(expected, aligned[name], 9);
            Assert.Equal(aligned[name], counterRotated[name], 9);
        }

        Dictionary<string, double> Measure(double angle)
        {
            var model = new HostedOpeningModel(Fixture);
            var w = model.Writer;
            int host = model.HostEntity[Opening(id).Host];
            var arc = model.Elements[model.ElementByEntity[host]].Location!;
            var centre = arc.ArcCenter!;
            double c = Math.Cos(angle), s = Math.Sin(angle);
            int origin = w.Add("IFCCARTESIANPOINT", FormattableString.Invariant($"({centre[0] * 0.3048:R},{(centre[1] + arc.ArcRadius!.Value) * 0.3048:R},1.)"));
            int xAxis = w.Add("IFCDIRECTION", FormattableString.Invariant($"({c:R},{s:R},0.)"));
            int zAxis = w.Add("IFCDIRECTION", "(0.,0.,1.)");
            int placement = w.Add("IFCAXIS2PLACEMENT3D", $"#{origin},#{zAxis},#{xAxis}");
            int profileOrigin = w.Add("IFCCARTESIANPOINT", "(0.,0.,0.)");
            int profileFrame = w.Add("IFCAXIS2PLACEMENT3D", $"#{profileOrigin},$,$");
            // In model space both versions have the same asymmetric triangular footprint.
            int[] points = new[] { (-1.5, -0.5), (1.5, -0.5), (-1.5, 0.5) }
                .Select(p => w.Add("IFCCARTESIANPOINT", FormattableString.Invariant($"({(c * p.Item1 + s * p.Item2):R},{(-s * p.Item1 + c * p.Item2):R})")))
                .ToArray();
            int loop = w.Add("IFCPOLYLINE", $"(#{points[0]},#{points[1]},#{points[2]},#{points[0]})");
            int profile = w.Add("IFCARBITRARYCLOSEDPROFILEDEF", $".AREA.,$,#{loop}");
            int solid = w.Add("IFCEXTRUDEDAREASOLID", $"#{profile},#{profileFrame},#{zAxis},2.");
            int rep = w.Add("IFCSHAPEREPRESENTATION", $"$,'Body','SweptSolid',(#{solid})");
            int shape = w.Add("IFCPRODUCTDEFINITIONSHAPE", $"$,$,(#{rep})");
            int opening = model.OpeningEntity[id];
            var snapshot = model.Snapshot();
            w.ReplaceArgs(Array.FindIndex(snapshot, e => e.Id == model.OpeningPlacement[id]), $"$,#{placement}");
            var args = IfcExporter.SplitStepArguments(model.Find(opening).Args);
            args[6] = $"#{shape}";
            w.ReplaceArgs(Array.FindIndex(snapshot, e => e.Id == opening), string.Join(',', args));
            model.ApplyQuantities();
            return model.LengthQuantities(opening);
        }
    }

    [Fact]
    public void CurvedWall_WithoutDecodedBodyKeepsTheOriginalFallbackFrame()
    {
        // An arc location and wall box alone don't establish a through-cut's depth.
        var wall = new Element
        {
            Id = 1,
            Location = new LocationCurve
            {
                CurveType = "Arc", ArcCenter = [20, 40, 0], ArcRadius = 10,
                ArcXDirection = [1, 0, 0], ArcYDirection = [0, 1, 0], ArcEndParameter = Math.PI / 2,
                StartPoint = [30, 40, 0], EndPoint = [20, 50, 0],
            },
            Geometry = new GeometryData { BoundingBox = [20, 39.5, 0, 30.5, 50.5, 10] },
            Parameters = [Dimension(-1001000, 1)],
        };
        var insert = new Element { Id = 2, Parameters = [Dimension(-1001301, 3), Dimension(-1001300, 7)] };

        Assert.True(IfcExporter.TryResolveHostedOpeningBox(insert, [24, 46, 1, 28, 50, 8], wall,
            new Dictionary<int, Element> { [1] = wall, [2] = insert }, default, out var opening));
        Assert.Equal(0.0, opening.AxisX, 9);
        Assert.Equal(1.0, opening.AxisY, 9);
        Assert.Equal(26.0, opening.CentreXFt, 9);
        Assert.Equal(48.0, opening.CentreYFt, 9);
        Assert.Equal(3.0, opening.WidthFt, 9);
        Assert.Equal(7.0, opening.HeightFt, 9);
        Assert.Equal(1.0, opening.DepthFt, 9);

        static Parameter Dimension(int id, double feet) => new() { Id = id, Value = feet, StorageType = StorageType.Double };
    }

    [Fact]
    public void CurvedWall_LegacyAxesStillUseTheProfileInTheModelFrame()
    {
        const string id = "arc-window";
        var model = new HostedOpeningModel(Fixture);
        model.ApplyQuantities(new IfcExporter { OpeningQuantitiesSwapped = true });

        var opening = Opening(id);
        var direction = opening.Expected.WidthDirection;
        var actual = model.LengthQuantities(model.OpeningEntity[id]);
        double modelX = opening.Expected.Width * Math.Abs(direction[0]) + opening.Expected.Depth * Math.Abs(direction[1]);
        double modelY = opening.Expected.Width * Math.Abs(direction[1]) + opening.Expected.Depth * Math.Abs(direction[0]);
        Assert.InRange(Math.Abs(actual["Width"] - modelY), 0, 2e-6); // Fixture direction is rounded.
        Assert.InRange(Math.Abs(actual["Height"] - modelX), 0, 2e-6);
        Assert.Equal(opening.Expected.Height, actual["Depth"], 9);
    }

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

    private static void AssertOpeningPlacement(HostedOpeningModel model, FixtureOpening opening, double factor)
    {
        string id = opening.Id;
        var (origin, xAxis) = model.WorldPlacement(model.OpeningPlacement[id]);
        Assert.Equal(opening.Expected.Origin.Select(v => v * factor), origin, new Within(1e-5 * factor));
        Assert.Equal(opening.Expected.WidthDirection, xAxis, new Within(1e-5));
        // Opening placement: the placement of the door or window is the one of its opening
        if (opening.Type is not null)
            Assert.Contains($",#{model.OpeningPlacement[id]},", model.Find(model.FillerEntity[id]).Args);
    }

    private static void AssertTypeAndMaterialAssociations(HostedOpeningModel model, FixtureOpening opening, double factor)
    {
        string id = opening.Id;
        var host = Fixture.HostOf(opening);
        var all = model.Snapshot();
        string[] Arguments(int entity) => IfcExporter.SplitStepArguments(model.Find(entity).Args);
        int Id(string reference) => int.Parse(reference[1..], CultureInfo.InvariantCulture);
        string NameOf(int entity, int position) => Arguments(entity)[position].Trim('\'');

        // the door or window is of the type the modeller chose, and the type is made of its material; an opening nothing fills has neither
        string openingReference = "#" + model.OpeningEntity[id];
        var voidRelation = Assert.Single(all, e => e.Type == "IFCRELVOIDSELEMENT" && IfcExporter.SplitStepArguments(e.Args)[5] == openingReference);
        Assert.Equal(model.HostEntity[host.Id], Id(Arguments(voidRelation.Id)[4]));
        if (opening.Type is null)
        {
            Assert.Null(opening.Expected.Type);
            Assert.Null(opening.Expected.Material);
            Assert.DoesNotContain(all, e => e.Type == "IFCRELFILLSELEMENT" && IfcExporter.SplitStepArguments(e.Args)[4] == openingReference);
        }
        else
        {
            var fillRelation = Assert.Single(all, e => e.Type == "IFCRELFILLSELEMENT" && IfcExporter.SplitStepArguments(e.Args)[4] == openingReference);
            Assert.Equal(model.FillerEntity[id], Id(Arguments(fillRelation.Id)[5]));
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
        Assert.InRange(Math.Abs(opening.Expected.Depth * factor - double.Parse(layerArguments[1], CultureInfo.InvariantCulture)), 0, 1e-9 * factor);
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
