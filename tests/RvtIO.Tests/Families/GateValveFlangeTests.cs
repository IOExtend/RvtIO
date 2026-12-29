using RvtIO.Families;
using RvtIO.Meshes;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>The four flanges of the sample gate valve: two families loaded into it, placed four times.
/// Every type of the valve shows them where Revit puts them.</summary>
public class GateValveFlangeTests
{
    private static readonly Lazy<RvtDocument> Valve = new(() =>
        RvtDocument.Open(TestFiles.FindRelative("families/gate-valve.rfa"), new RvtReaderOptions { R22Layout = true }));

    private const double Millimetre = 1 / 304.8;

    // The family type the file was saved at, «Ду=80».
    private const int SavedType = 1;

    // The flange of the DIN family stands on the outside of each end of the valve and the plain flange of the other family on the
    // inside of it: the one at +x is 10164284 (DIN) and 10164299 (plain), the one at -x 10164292 and 10164298.
    private const int DinRight = 10164284, DinLeft = 10164292, PlainLeft = 10164298, PlainRight = 10164299;

    private static (double[] Min, double[] Max) Box(ElementMesh element)
    {
        double[] min = [double.MaxValue, double.MaxValue, double.MaxValue], max = [double.MinValue, double.MinValue, double.MinValue];
        foreach (var mesh in element.Meshes)
            for (int i = 0; i < mesh.Positions.Length; i++)
            {
                double value = mesh.Positions[i] / Millimetre;
                min[i % 3] = Math.Min(min[i % 3], value);
                max[i % 3] = Math.Max(max[i % 3], value);
            }
        return (min, max);
    }

    private static IReadOnlyList<ElementMesh> Computed(string type)
    {
        var types = Valve.Value.FamilyTypes!.Types.ToList();
        var result = ElementMeshes.ComputeFamilyType(Valve.Value, types.FindIndex(candidate => candidate.Name == type));
        Assert.Null(result.Refusal);
        return result.Elements!;
    }

    // Revit 2022 opened the valve on 2026-12-02 and gave, for each flange in each of the 14 types, the box of its solid, in mm: the
    // distances of its two ends from the middle of the valve, and the half-width of its section along y and along z. Revit cuts a
    // circle into as many flat faces as it likes (the half-width along z is smaller than the one along y where its flat faces
    // have no corner on the z axis); the file stores the circle of these flanges as eight, and the flanges are drawn with them.
    // The ends are exact; the half-width is that of the circle where a corner of the eight lies on the axis, and at most 1 % of it
    // above what Revit gives for the other axis.
    [SkippableTheory]
    [InlineData("Ду=100", 95, 115, 110, 110, 75, 95, 110, 110)]
    [InlineData("Ду=80", 90, 110, 100, 100, 70, 90, 100, 100)]
    [InlineData("Ду=300", 135, 163, 230, 230, 107, 135, 235, 235)]
    [InlineData("Ду=125", 100, 122, 125, 125, 78, 100, 110, 110)]
    [InlineData("Ду=250", 125, 151, 202.5, 201.024, 99, 125, 202.5, 201.024)]
    [InlineData("Ду=600", 195, 231, 420, 418.565, 149, 195, 420, 418.565)]
    [InlineData("Ду=150", 105, 127, 142.5, 142.5, 83, 105, 142.5, 142.5)]
    [InlineData("Ду=50", 75, 93, 82.5, 82.5, 59, 75, 82.5, 82.5)]
    [InlineData("Ду=450", 165, 199, 320, 320, 127, 165, 320, 320)]
    [InlineData("Ду=200", 115, 139, 170, 170, 91, 115, 170, 170)]
    [InlineData("Ду=500", 175, 209, 357.5, 355.975, 133, 175, 357.5, 355.975)]
    [InlineData("Ду=65", 85, 103, 92.5, 92.5, 67, 85, 92.5, 92.5)]
    [InlineData("Ду=400", 155, 187, 290, 288.411, 119, 155, 290, 288.411)]
    [InlineData("Ду=350", 145, 175, 260, 258.576, 113, 145, 260, 258.576)]
    public void TheFlangesStandWhereRevitPutsThemInEveryType(string type, double dinIn, double dinOut, double dinY, double dinZ,
        double plainIn, double plainOut, double plainY, double plainZ)
    {
        var elements = Computed(type);

        void Check(int id, double from, double to, double y, double z)
        {
            var element = Assert.Single(elements, candidate => candidate.ElementId == id);
            Assert.NotEmpty(element.Meshes);
            var (min, max) = Box(element);
            Assert.Equal(from, min[0], 1e-3);
            Assert.Equal(to, max[0], 1e-3);
            foreach (var (found, revit, axis) in new[] { (max[1], y, "y"), (max[2], z, "z"), (-min[1], y, "-y"), (-min[2], z, "-z") })
                Assert.True(found >= revit - 1e-3 && found <= revit * 1.01, $"{id} {axis}: {found} against Revit's {revit}");
        }
        Check(DinRight, dinIn, dinOut, dinY, dinZ);
        Check(DinLeft, -dinOut, -dinIn, dinY, dinZ);
        Check(PlainLeft, -plainOut, -plainIn, plainY, plainZ);
        Check(PlainRight, plainIn, plainOut, plainY, plainZ);
    }

    // Every type of the valve is drawn: the body, the ring, the stem with its rim and the bar, and the four flanges.
    [SkippableFact]
    public void EveryTypeOfTheValveIsDrawnWithItsFourFlanges()
    {
        var types = Valve.Value.FamilyTypes!.Types;
        Assert.Equal(14, types.Count);
        foreach (var type in types)
        {
            var elements = Computed(type.Name);
            foreach (int id in new[] { 10164267, 10164308, 10164354, DinRight, DinLeft, PlainLeft, PlainRight })
                Assert.True(elements.Single(element => element.ElementId == id).Meshes.Count > 0, $"{type.Name}: {id} has no shape");
        }
    }

    // The volume of a flange is that of what its two circles and its length draw, from the sizes solved for the type. Revit gives the
    // volume of the exact circles: the faces the file stores cut a circle into eight, and are drawn so, but the volume is not taken
    // from them.
    private static double ExactVolume(RvtDocument document, string type, int placementId)
    {
        var family = document.RawData.Family!;
        var types = family.Types!.Types.ToList();
        int index = types.FindIndex(candidate => candidate.Name == type);
        Assert.Null(ElementMeshes.ComputeFamilyType(document, index).Refusal);
        var prepared = family.Prepared!;
        // What a type is given includes where the flanges put the planes the host measures them by.
        var values = ElementMeshes.ValuesIn(prepared, family.Types!, index);
        var host = FamilySolver.Solve(prepared.Model!, values);
        Assert.Null(host.Refusal);
        var placement = prepared.Model!.Placements.Single(item => item.ElementId == placementId);
        var (nested, refusal) = FamilyNested.Solve(prepared.Nested![placementId].Shape, placement, family.Records!, values, host.Positions!);
        Assert.Null(refusal);
        double volume = 0;
        foreach (var extrusion in nested!.Shape.Model.Extrusions)
        {
            double length = Math.Abs(nested.Positions[extrusion.End] - nested.Positions[extrusion.Start]);
            var radii = extrusion.Arcs!.Select(loop => nested.Positions[loop[0]!.Value.Radius]).OrderByDescending(radius => radius).ToList();
            Assert.Equal(2, radii.Count);
            volume += Math.PI * length * (radii[0] * radii[0] - radii[1] * radii[1]);
        }
        return volume / Math.Pow(Millimetre, 3);
    }

    // Revit's volume of a flange of each family in each type, mm3: the two flanges of a family are alike. The volume solved here is
    // within 1e-4 of them (4.8e-5 at most, for the DIN flange; the plain one within 1e-4 as well); the tolerance is chosen here, as
    // twice the largest deviation measured, the way the ring of the valve is held to 1e-4.
    [SkippableTheory]
    [InlineData("Ду=100", 547940, 544276.3)]
    [InlineData("Ду=80", 478388.4, 474571.6)]
    [InlineData("Ду=300", 2458238.3, 2703333.7)]
    [InlineData("Ду=125", 745921.6, 532017.6)]
    [InlineData("Ду=250", 1927920.6, 1920440.1)]
    [InlineData("Ду=600", 9064856.9, 11750826.7)]
    [InlineData("Ду=150", 929166, 924230)]
    [InlineData("Ду=50", 309893.2, 266486.3)]
    [InlineData("Ду=450", 5193811.5, 5837533.7)]
    [InlineData("Ду=200", 1321818.9, 1309425.9)]
    [InlineData("Ду=500", 6538515.8, 8175999.7)]
    [InlineData("Ду=65", 378525.9, 376264)]
    [InlineData("Ду=400", 4130859.8, 4654560.9)]
    [InlineData("Ду=350", 3238036, 3445836.3)]
    public void TheFlangesHaveTheVolumeRevitGivesInEveryType(string type, double din, double plain)
    {
        var document = Valve.Value;

        foreach (int id in new[] { DinRight, DinLeft })
            Assert.Equal(din, ExactVolume(document, type, id), din * 1e-4);
        foreach (int id in new[] { PlainLeft, PlainRight })
            Assert.Equal(plain, ExactVolume(document, type, id), plain * 1e-4);
    }

    private static RvtDocument Fresh() =>
        RvtDocument.Open(TestFiles.FindRelative("families/gate-valve.rfa"), new RvtReaderOptions { R22Layout = true });

    // The definition of a shared parameter is in the first block of the file, for the family of the file and for every family loaded
    // into it: a dimension of the DIN flange is labelled by one, which holds 100 mm.
    [SkippableFact]
    public void TheSharedParameterOfALoadedFamilyIsReadFromTheFirstBlock()
    {
        var family = Fresh().RawData.Family!;

        var din = Assert.Single(family.Nested!, nested => nested.Link.OwnerId == 9999520);
        var shared = Assert.Single(din.Data.Types!.Types[0].Parameters, parameter => parameter.Id == 7000448);
        Assert.Equal(StorageType.Double, shared.StorageType);
        Assert.Equal(100 * Millimetre, (double)shared.Value!, 1e-9);
    }

    private static FamilyData With(FamilyData family, IReadOnlyList<NestedFamilyData>? nested = null) => new()
    {
        Elements = family.Elements, Types = family.Types, TypesError = family.TypesError, Records = family.Records,
        Nested = nested ?? family.Nested, NestedError = family.NestedError,
    };

    // A flange whose family has no document of its own in the file is not drawn in any type, and the refusal names the family.
    [SkippableFact]
    public void AFlangeWhoseFamilyHasNoDocumentIsRefused()
    {
        var document = Fresh();
        var family = document.RawData.Family!;
        document.RawData.Family = With(family, [.. family.Nested!.Where(nested => nested.Link.HostFamilyId != 10164490)]);

        var result = ElementMeshes.ComputeFamilyType(document, SavedType);

        Assert.Null(result.Elements);
        Assert.Equal("unrecognized-reference", result.Refusal!.Code);
        Assert.Contains("10164490", result.Refusal.Detail);
    }

    // The type of the host that chooses another type of the loaded family for a flange has a flange this code does not know: that
    // type is refused, and the others are drawn. The host measures a plane of that flange, which is then not placed for the type,
    // so the refusal names that plane.
    [SkippableFact]
    public void ATypeThatChoosesAnotherTypeForAFlangeIsRefusedAlone()
    {
        var document = Fresh();
        var types = document.RawData.Family!.Types!.Types;
        int other = types.ToList().FindIndex(candidate => candidate.Name == "Ду=100");
        types[other].Parameters.Single(parameter => parameter.Id == 10164283).Value = 10164382;

        var refused = ElementMeshes.ComputeFamilyType(document, other);
        var saved = ElementMeshes.ComputeFamilyType(document, SavedType);

        Assert.Null(refused.Elements);
        Assert.Equal("unsupported-construct", refused.Refusal!.Code);
        Assert.Contains($"of instance {DinRight} measured by", refused.Refusal.Detail);
        Assert.Null(saved.Refusal);
    }

    // Which type an instance is of is told by the numbers of its symbol, so the model keeps those of every type.
    [SkippableFact]
    public void ALoadedFamilyOfSeveralTypesKeepsTheNumbersOfEach()
    {
        var document = Fresh();
        var nested = document.RawData.Family!.Nested![0];
        var type = nested.Data.Types!.Types[0];
        var two = new FamilyData
        {
            Elements = nested.Data.Elements, Records = nested.Data.Records,
            Types = new RvtFamilyTypes(0, [type, type with { Name = "other" }]),
        };

        var (shape, refusal) = FamilyNested.Prepare(nested with { Data = two }, document.RawData);

        Assert.Null(refusal);
        Assert.Equal(2, shape!.Types.Count);
    }

    // A box of 1 by 1 by 2 along x, placed with its x axis turned about (-1) or kept (1): it stands from 0 to 2 or from -2 to 0, and
    // every face looks outward, the corners running the way the normal says. The mirror (a negative determinant) is the one that
    // turns the corners the other way round.
    [Theory]
    [InlineData(1, 1, 1)]
    [InlineData(-1, 1, 1)]
    [InlineData(-1, -1, 1)]
    [InlineData(1, -1, 1)]
    public void AnInstanceKeepsItsFacesLookingOutwardWhateverItsBasis(double x, double y, double z)
    {
        var square = new FamilyVertex[] { new(0, 0, 0), new(0, 1, 0), new(0, 1, 1), new(0, 0, 1) };
        var extrusion = new FamilyExtrusion(7, [square], 0, 0, 2, new Dictionary<FamilyFaceKey, int>(), null, null);
        var model = new FamilyModel([new(0, false), new(1, false), new(2, false)], [], [extrusion]);
        var shape = new NestedShape
        {
            Link = new(1, 1, 1, new Dictionary<long, long>()), Model = model, Formulas = null!, TypeValues = new Dictionary<long, double>(),
        };
        var placement = new FamilyPlacement(8, 1, 1, [0, 0, 0], [[x, 0, 0], [0, y, 0], [0, 0, z]], null);

        var faces = FamilyNested.Faces(new NestedSolution(shape, [0, 1, 2], [0, 0, 0]), placement);

        Assert.Equal(6, faces.Count);
        double[] middle = [x, 0.5 * y, 0.5 * z];
        foreach (var (_, _, face) in faces)
        {
            var corners = face.OuterVertices!;
            // The normal of the corners in their order (Newell's method) is the normal of the face.
            double[] newell = [0, 0, 0];
            for (int i = 0; i < corners.Count; i++)
            {
                var (a, b) = (corners[i], corners[(i + 1) % corners.Count]);
                newell[0] += (a[1] - b[1]) * (a[2] + b[2]);
                newell[1] += (a[2] - b[2]) * (a[0] + b[0]);
                newell[2] += (a[0] - b[0]) * (a[1] + b[1]);
            }
            Assert.True(newell[0] * face.Normal[0] + newell[1] * face.Normal[1] + newell[2] * face.Normal[2] > 0);
            // Outward: the corner of the face lies on the side of the middle of the box that its normal points to.
            Assert.True(Enumerable.Range(0, 3).Sum(axis => (corners[0][axis] - middle[axis]) * face.Normal[axis]) > 0);
        }
    }
}
