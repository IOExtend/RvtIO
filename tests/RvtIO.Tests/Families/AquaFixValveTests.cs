using RvtIO.Families;
using RvtIO.Meshes;
using RvtIO.Model;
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

        var revolution = Assert.Single(records.Revolutions!, item => item.Id == 10164308);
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

    // The stem with its rim, a revolution, and the bar across the rim, an extrusion, are joined into one shape.
    [SkippableFact]
    public void TheCombinationOfTheStemTheRimAndTheBarIsReadWithItsMembers()
    {
        var records = Records();

        var combination = Assert.Single(records.Combinations!);
        Assert.Equal(10164354, combination.Id);
        Assert.Equal([10164322, 10164350], combination.Members.Order());
        Assert.Contains(records.Revolutions!, revolution => revolution.Id == 10164322);
        Assert.Contains(records.Extrusions, extrusion => extrusion.Id == 10164350);
    }

    // The valve with its four flanges taken away from what the file says of it: what the family computes of all the rest.
    private static readonly int[] Flanges = [10164284, 10164292, 10164298, 10164299];

    private static RvtDocument WithoutFlanges()
    {
        var document = RvtDocument.Open(TestFiles.FindRelative("families/aquafix-valve.rfa"), new RvtReaderOptions { R22Layout = true });
        var family = document.RawData.Family!;
        document.RawData.Family = new FamilyData
        {
            Elements = [.. family.Elements.Where(facts => !Flanges.Contains(facts.ElementId))],
            Types = family.Types, TypesError = family.TypesError,
            Records = family.Records! with
            {
                // What places the flanges: four alignments of a face of each to a reference plane, and the line (10164399) that
                // turns a work plane, with its sketch. Two more alignments (10164355, 10164372) hold a face of the combination.
                Dimensions = [.. family.Records!.Dimensions.Where(d => !d.References.Any(r => Flanges.Contains(r.ElementId) || r.ElementId == 10164354 || r.ElementId == 10164399))],
                Constraints = [.. family.Records.Constraints.Where(constraint => constraint.SketchId != 10164398)],
                Referrers = [.. family.Records.Referrers.Where(referrer => !Flanges.Contains(referrer.RecordId) && referrer.RecordId != 10164402)],
                UnsupportedContent = [.. family.Records.UnsupportedContent.Where(entry => !Flanges.Any(id => entry.EndsWith(" " + id)))],
            },
        };
        return document;
    }

    // The family type the file was saved at, «Ду=80».
    private const int SavedType = 1;

    private static (FamilyModel Model, double[] Positions) Solved(string typeName)
    {
        var family = WithoutFlanges().RawData.Family!;
        var (model, refusal) = FamilyModelBuilder.Build(family.Records!);
        Assert.Null(refusal);
        var type = family.Types!.Types.Single(candidate => candidate.Name == typeName);
        var values = new Dictionary<long, double>();
        foreach (var parameter in type.Parameters)
            if (parameter.Value is double real) values[parameter.Id] = real;
            else if (parameter.Value is int whole) values[parameter.Id] = whole;
        var solution = FamilySolver.Solve(model!, values);
        Assert.Null(solution.Refusal);
        return (model!, solution.Positions!);
    }

    private const double Millimetre = 1 / 304.8;

    // Revit 2022 opened the valve on 2026-12-02 and gave, for each of its 14 types, the volume of the revolution of the body (10164308)
    // and of the ring (10164267), in mm3. Revit lists the types in an order of its own; the types are named here by what the volumes
    // and the box of the combination below say of them, three quantities that agree on all 14. The sizes solved from the values the
    // file stores for a type give the volumes Revit gives: the ring to 1e-4 of them (5.2e-5 at most), the body to 1e-3 (7.8e-4 at most). What is left of
    // the body is not explained; five parameters of the valve are given by formulas, which Revit computes again and the file stores the values of.
    [SkippableTheory]
    [InlineData("Ду=100", 2299298.2, 802199)]
    [InlineData("Ду=80", 1777020.7, 624267.7)]
    [InlineData("Ду=300", 9040708.9, 3175622.4)]
    [InlineData("Ду=125", 2713790.1, 1032906.6)]
    [InlineData("Ду=250", 7125858.2, 2469174.6)]
    [InlineData("Ду=600", 36099331.9, 8997908.2)]
    [InlineData("Ду=150", 3540699.4, 1282462.9)]
    [InlineData("Ду=50", 1189951.1, 350585.1)]
    [InlineData("Ду=450", 19303709.4, 5747482.9)]
    [InlineData("Ду=200", 4953679.7, 1838121.4)]
    [InlineData("Ду=500", 25978657.1, 6755673.7)]
    [InlineData("Ду=65", 1480374.7, 493458)]
    [InlineData("Ду=400", 14533062, 4814761.1)]
    [InlineData("Ду=350", 12026178.5, 3957855.8)]
    public void TheBodyAndTheRingOfTheValveHaveTheVolumeRevitGivesInEveryType(string type, double body, double ring)
    {
        var (model, positions) = Solved(type);

        // The body turns a loop of straight lines: by Pappus, the volume is that of the area of the loop turned about its centroid.
        var loop = Assert.Single(FamilyRevolutionBuilder.Profiles(model.Revolutions.Single(item => item.ElementId == 10164308), positions));
        double sum = 0;
        for (int i = 0; i < loop.Length; i++)
        {
            var (a, b) = (loop[i], loop[(i + 1) % loop.Length]);
            sum += (Math.Abs(a.D) + Math.Abs(b.D)) * (Math.Abs(a.D) * b.V - Math.Abs(b.D) * a.V);
        }
        Assert.Equal(body, Math.PI / 3 * Math.Abs(sum) / Math.Pow(Millimetre, 3), body * 1e-3);

        // The ring is a cylinder with a hole: the length of the extrusion times the area between its circles.
        var extrusion = model.Extrusions.Single(item => item.ElementId == 10164267);
        double outer = positions[extrusion.Arcs![0][0]!.Value.Radius], inner = positions[extrusion.Arcs[1][0]!.Value.Radius];
        double length = Math.Abs(positions[extrusion.End] - positions[extrusion.Start]);
        Assert.Equal(ring, Math.PI * length * (outer * outer - inner * inner) / Math.Pow(Millimetre, 3), ring * 1e-4);
    }

    // The box of the combination of the stem, the rim and the bar, in the two types where Revit's bar sits where the file puts it
    // (in the others the bar follows the rim, and the alignments that say so hold a face of the combination, which is not read) and
    // whose rim Revit cuts, as here, into 18 facets: half the width along x and along y, and the top.
    [SkippableTheory]
    [InlineData("Ду=100", 101, 99.466, 340)]
    [InlineData("Ду=80", 97.5, 96.019, 290)]
    public void TheBoxOfTheCombinationOfTheValveIsTheBoxRevitGives(string type, double halfX, double halfY, double top)
    {
        var (model, positions) = Solved(type);

        var combination = Assert.Single(model.Combinations);
        var corners = combination.Members.SelectMany(member => model.Extrusions.SingleOrDefault(item => item.ElementId == member) is { } extrusion
                ? FamilyExtrusionBuilder.Faces(extrusion, positions, _ => 0)
                : FamilyRevolutionBuilder.Faces(model.Revolutions.Single(item => item.ElementId == member), positions, _ => 0))
            .SelectMany(face => face.OuterVertices!).ToList();

        Assert.Equal(halfX, corners.Max(corner => Math.Abs(corner[0])) / Millimetre, 1e-3);
        Assert.Equal(halfY, corners.Max(corner => Math.Abs(corner[1])) / Millimetre, 1e-3);
        Assert.Equal(top, corners.Max(corner => corner[2]) / Millimetre, 1e-3);
    }

    // The file stores the faces of the body with corners inside its surfaces, on the chords of an octagon where the sections of
    // Revit's mesh meet (50 of 72 faces, by up to 3.8 mm inside): corners on a chord between two neighbouring corners of the circle
    // are corners of its surface, and the body matches.
    [SkippableFact]
    public void TheStoredFacesOfTheBodyOfTheValveMatchItsSurfacesWithTheirCornersOnChords()
    {
        var document = WithoutFlanges();
        var (model, positions) = Solved("Ду=80");
        var element = document.RawData.Elements.Single(item => item.Id == 10164308);

        var matched = FamilyRevolutionBuilder.Match(model.Revolutions.Single(item => item.ElementId == 10164308), positions,
            (element.SerializedComputedSymbolGeometry ?? element.Geometry)!.Faces);

        Assert.NotNull(matched);
    }

    // The stem and the rim: the file stores the rim as an octagon with its corners at ±90 degrees cut at y = ±96.02 mm (corners at
    // 96.085 mm and ±87.9, ±92.1 degrees), the height of the top side of Revit's own rim of 18 facets, and stores no corner at 90
    // degrees. Those corners are on the sides of the octagon the other corners of the circle define, to 1e-12 mm: the corners the
    // file cut away are corners of that polygon all the same, and the valve is computed with its four flanges.
    [SkippableFact]
    public void TheValveIsComputedInTheTypeTheFileWasSavedAt()
    {
        var document = RvtDocument.Open(TestFiles.FindRelative("families/aquafix-valve.rfa"), new RvtReaderOptions { R22Layout = true });

        var computed = ElementMeshes.ComputeFamilyType(document, SavedType);

        Assert.Null(computed.Refusal);
        Assert.Equal([10164267, 10164284, 10164292, 10164298, 10164299, 10164308, 10164354],
            computed.Elements!.Select(element => element.ElementId).Order());
    }

    [SkippableFact]
    public void TheValveIsComputedInEveryType()
    {
        var document = RvtDocument.Open(TestFiles.FindRelative("families/aquafix-valve.rfa"), new RvtReaderOptions { R22Layout = true });
        var types = document.RawData.Family!.Types!.Types;

        var outcome = Enumerable.Range(0, types.Count).Select(index =>
        {
            var computed = ElementMeshes.ComputeFamilyType(document, index);
            return types[index].Name + ": " + (computed.Refusal is { } refusal ? refusal.Code + " " + refusal.Detail : "computed");
        }).ToList();

        Assert.Equal([], outcome.Where(line => !line.EndsWith("computed")));
    }

    // The valve holds nothing that is shown and cannot be computed: its four flanges are families loaded into it and placed, and
    // the symbol of the parking space is not shown in the Fine level.
    [SkippableFact]
    public void NothingTheValveShowsIsLeftUnsupported()
    {
        var records = Records();

        Assert.Empty(records.UnsupportedContent);
        Assert.Equal([10164284, 10164292, 10164298, 10164299], records.Instances!.Where(instance => instance.Shown).Select(instance => instance.Id).Order());
        Assert.Contains(records.Instances!, instance => instance.Id == 10164406 && !instance.Shown);
    }
}
