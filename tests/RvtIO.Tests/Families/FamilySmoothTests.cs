using System.Globalization;
using RvtIO.Families;
using RvtIO.Meshes;
using RvtIO.Scene;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>The file stores a circle of a family as a few flat faces (eight for the circles of the flanges of the valve), Revit shows it
/// smooth. For showing, the circles are cut into 720 facets: the volume of the solid drawn is that of the exact solid to 1.3e-5.</summary>
public class FamilySmoothTests
{
    private const double Millimetre = 1 / 304.8;

    // The ring of the flange of the valve in miniature: two circles, the hole drawn the other way round, an outer radius 2, an inner
    // radius 1 and a length 1. Each circle is two halves of six facets.
    private static (FamilyExtrusion Ring, double[] Positions) Ring()
    {
        // 0, 1 centre; 2, 3 outer and inner radius; 4, 5 ends of the extrusion; 6..9 the corners at +-2 and +-1 on the axis of U.
        double[] positions = [0, 0, 2, 1, 0, 1, 2, -2, 1, -1];
        FamilyVertex Corner(int u) => new(u, 1, 1);
        FamilyArcSegment Half(int radius, int way, int quarter) => new(0, 1, radius, way, quarter, 2, 6);
        var ring = new FamilyExtrusion(50, [[Corner(6), Corner(7)], [Corner(8), Corner(9)]], 2, 4, 5,
            new Dictionary<FamilyFaceKey, int>(), null, null,
            [[Half(2, 1, 0), Half(2, 1, 2)], [Half(3, -1, 0), Half(3, -1, 2)]]);
        return (ring, positions);
    }

    private static double Area(List<double[]> loop) =>
        Math.Abs(Enumerable.Range(0, loop.Count).Sum(i => loop[i][0] * loop[(i + 1) % loop.Count][1] - loop[(i + 1) % loop.Count][0] * loop[i][1])) / 2;

    [Fact]
    public void TheCirclesOfAnExtrusionAreCutIntoTheFacetsAskedFor()
    {
        var (ring, positions) = Ring();

        var cap = FamilyExtrusionBuilder.Faces(ring, positions, _ => 0, 720).First(face => face.InnerVertices != null);

        Assert.Equal(720, cap.OuterVertices!.Count);
        Assert.Equal(720, Assert.Single(cap.InnerVertices!).Count);
        // The length is 1, so the volume is the area between the circles: 3 pi.
        Assert.Equal(3 * Math.PI, Area(cap.OuterVertices) - Area(cap.InnerVertices[0]), 3 * Math.PI * 2e-5);
    }

    [Fact]
    public void TheFacetsOfTheFileAreKeptWhenNoDegreeIsAskedAndNeverCutCoarser()
    {
        var (ring, positions) = Ring();

        Assert.Equal(12, FamilyExtrusionBuilder.Faces(ring, positions, _ => 0).First(face => face.InnerVertices != null).OuterVertices!.Count);
        // Four facets for a circle would give two for a half, fewer than the six of the file.
        Assert.Equal(12, FamilyExtrusionBuilder.Faces(ring, positions, _ => 0, 4).First(face => face.InnerVertices != null).OuterVertices!.Count);
    }

    // A cylinder of radius 1 and height 2: a disc at each end and a side of facets.
    [Fact]
    public void ARevolutionIsCutIntoTheFacetsAskedFor()
    {
        var (model, refusal) = FamilyModelBuilder.Build(SyntheticRevolution.Cylinder());
        Assert.Null(refusal);
        double[] stored = [.. model!.Variables.Select(variable => variable.Stored)];

        var faces = FamilyRevolutionBuilder.Faces(Assert.Single(model.Revolutions), stored, _ => 0, 720);

        Assert.Equal(1 + 720 + 1, faces.Count);
        double volume = 0;
        foreach (var face in faces)
        {
            var ring = face.OuterVertices!;
            // A sixth of the vector area of the ring, twice, times a point of it: the part of the volume it bounds with the origin.
            double x = 0, y = 0, z = 0;
            for (int i = 0; i < ring.Count; i++)
            {
                var (a, b) = (ring[i], ring[(i + 1) % ring.Count]);
                x += (a[1] - b[1]) * (a[2] + b[2]);
                y += (a[2] - b[2]) * (a[0] + b[0]);
                z += (a[0] - b[0]) * (a[1] + b[1]);
            }
            volume += (x * ring[0][0] + y * ring[0][1] + z * ring[0][2]) / 6;
        }
        Assert.Equal(2 * Math.PI, Math.Abs(volume), 2 * Math.PI * 2e-5);
    }

    // The volume of what is drawn. The file stores the caps of a circle facing inward, so the triangles of a mesh do not all wind
    // the same way: they are turned to one side by walking over the edges that two of them share, and each closed piece counts
    // for its own volume. A piece with an open edge is not a solid.
    private static double DrawnVolume(ElementMesh element)
    {
        double total = 0;
        foreach (var mesh in element.Meshes)
        {
            var p = mesh.Positions;
            int triangles = mesh.Indices.Length / 3;
            long Key(int vertex) => (long)Math.Round(p[vertex * 3] / Millimetre * 100) * 1000003L * 1000003L
                + (long)Math.Round(p[vertex * 3 + 1] / Millimetre * 100) * 1000003L + (long)Math.Round(p[vertex * 3 + 2] / Millimetre * 100);
            var corner = new long[triangles, 3];
            var edges = new Dictionary<(long, long), List<int>>();
            double Signed(int t, bool flip)
            {
                int i = mesh.Indices[t * 3] * 3, j = mesh.Indices[t * 3 + 1] * 3, k = mesh.Indices[t * 3 + 2] * 3;
                if (flip) (j, k) = (k, j);
                return (p[i] * (p[j + 1] * p[k + 2] - p[j + 2] * p[k + 1]) - p[i + 1] * (p[j] * p[k + 2] - p[j + 2] * p[k])
                    + p[i + 2] * (p[j] * p[k + 1] - p[j + 1] * p[k])) / 6;
            }
            for (int t = 0; t < triangles; t++)
                for (int c = 0; c < 3; c++)
                {
                    corner[t, c] = Key(mesh.Indices[t * 3 + c]);
                    long a = corner[t, c], b = Key(mesh.Indices[t * 3 + (c + 1) % 3]);
                    var edge = a < b ? (a, b) : (b, a);
                    if (!edges.TryGetValue(edge, out var list)) edges[edge] = list = [];
                    list.Add(t);
                }
            var turned = new int[triangles];
            Array.Fill(turned, -1);
            for (int start = 0; start < triangles; start++)
            {
                if (turned[start] != -1) continue;
                turned[start] = 0;
                var queue = new Queue<int>([start]);
                double piece = 0;
                while (queue.Count > 0)
                {
                    int t = queue.Dequeue();
                    piece += Signed(t, turned[t] == 1);
                    for (int c = 0; c < 3; c++)
                    {
                        long a = corner[t, c], b = corner[t, (c + 1) % 3];
                        if (turned[t] == 1) (a, b) = (b, a);
                        var list = edges[a < b ? (a, b) : (b, a)];
                        Assert.True(list.Count >= 2, $"element {element.ElementId} has an open edge");
                        if (list.Count > 2) continue;
                        int other = list[0] == t ? list[1] : list[0];
                        int at = Enumerable.Range(0, 3).First(n => corner[other, n] == a && corner[other, (n + 1) % 3] == b
                            || corner[other, n] == b && corner[other, (n + 1) % 3] == a);
                        if (turned[other] == -1)
                        {
                            // The neighbour must walk the shared edge the other way round.
                            turned[other] = corner[other, at] == a ? 1 : 0;
                            queue.Enqueue(other);
                        }
                    }
                }
                total += Math.Abs(piece);
            }
        }
        return total / Math.Pow(Millimetre, 3);
    }

    // The box of what is shown of an element, in mm.
    private static (double[] Min, double[] Max) BoxOf(ElementMesh element)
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

    private static readonly Lazy<RvtDocument> Valve = new(() =>
        RvtDocument.Open(TestFiles.FindRelative("families/aquafix-valve.rfa"), new RvtReaderOptions { R22Layout = true }));

    // Revit 2022 gave the volume of the body (10164308), the ring (10164267) and a flange of each family (10164284, the DIN flange,
    // and 10164298, the plain one) in each of the 14 types, mm3 (the same figures as in AquaFixValveTests and AquaFixFlangeTests).
    // What the viewer shows of them, with the circles cut into 720 facets, has those volumes: the ring to 1e-4 and the body to 1e-3,
    // as the exact sizes do (measured at most 6.4e-5 for the ring and 7.7e-4 for the body), and the flanges to 1e-4, the tolerance
    // chosen here for the flanges at about three times the largest deviation measured, 3.5e-5.
    [SkippableTheory]
    [InlineData("Ду=100", 2299298.2, 802199, 547940, 544276.3)]
    [InlineData("Ду=80", 1777020.7, 624267.7, 478388.4, 474571.6)]
    [InlineData("Ду=300", 9040708.9, 3175622.4, 2458238.3, 2703333.7)]
    [InlineData("Ду=125", 2713790.1, 1032906.6, 745921.6, 532017.6)]
    [InlineData("Ду=250", 7125858.2, 2469174.6, 1927920.6, 1920440.1)]
    [InlineData("Ду=600", 36099331.9, 8997908.2, 9064856.9, 11750826.7)]
    [InlineData("Ду=150", 3540699.4, 1282462.9, 929166, 924230)]
    [InlineData("Ду=50", 1189951.1, 350585.1, 309893.2, 266486.3)]
    [InlineData("Ду=450", 19303709.4, 5747482.9, 5193811.5, 5837533.7)]
    [InlineData("Ду=200", 4953679.7, 1838121.4, 1321818.9, 1309425.9)]
    [InlineData("Ду=500", 25978657.1, 6755673.7, 6538515.8, 8175999.7)]
    [InlineData("Ду=65", 1480374.7, 493458, 378525.9, 376264)]
    [InlineData("Ду=400", 14533062, 4814761.1, 4130859.8, 4654560.9)]
    [InlineData("Ду=350", 12026178.5, 3957855.8, 3238036, 3445836.3)]
    public void WhatIsShownOfTheValveHasTheVolumeRevitGivesInEveryType(string type, double body, double ring, double din, double plain)
    {
        var document = Valve.Value;
        int index = document.FamilyTypes!.Types.ToList().FindIndex(candidate => candidate.Name == type);

        var computed = ElementMeshes.ComputeFamilyType(document, index, smooth: true);

        Assert.Null(computed.Refusal);
        double VolumeOf(int id) => DrawnVolume(Assert.Single(computed.Elements!, element => element.ElementId == id));
        Assert.Equal(body, VolumeOf(10164308), body * 1e-3);
        Assert.Equal(ring, VolumeOf(10164267), ring * 1e-4);
        foreach (int id in new[] { 10164284, 10164292 }) Assert.Equal(din, VolumeOf(id), din * 1e-4);
        foreach (int id in new[] { 10164298, 10164299 }) Assert.Equal(plain, VolumeOf(id), plain * 1e-4);
    }

    // Revit 2022 gave the box of the body (10164308) and of the ring (10164267) in each of the 14 types, mm: the half-widths of the
    // body along x and y and its height, the half-length of the ring and its half-widths along y and z. Revit's box is that of its
    // own cut of a circle, which has a corner on one axis and may have none on the other, so its two half-widths differ by up to
    // 2.5 % (the body of Ду=50: 57.857 and 56.407). What the viewer shows is the circle cut into 720 facets, with corners on both
    // axes: its half-width on each is the larger of Revit's two, so it is never smaller than Revit's and equals it where Revit has
    // a corner. The height of the body and the length of the ring are Revit's to 1e-3.
    [SkippableTheory]
    [InlineData("Ду=100", 69.286, 69.286, 290, 95, 62, 62)]
    [InlineData("Ду=80", 66.429, 66.429, 240, 90, 52, 52)]
    [InlineData("Ду=300", 92.143, 90.743, 640, 135, 162, 162)]
    [InlineData("Ду=125", 72.143, 72.143, 315, 100, 74.5, 74.5)]
    [InlineData("Ду=250", 86.429, 85.116, 580, 125, 137, 137)]
    [InlineData("Ду=600", 126.429, 126.429, 1300, 195, 312, 312)]
    [InlineData("Ду=150", 75, 75, 385, 105, 87, 87)]
    [InlineData("Ду=50", 57.857, 56.407, 220, 75, 37, 37)]
    [InlineData("Ду=450", 109.286, 109.286, 950, 165, 237, 237)]
    [InlineData("Ду=200", 80.714, 80.714, 463, 115, 112, 112)]
    [InlineData("Ду=500", 115, 115, 1150, 175, 262, 260.565)]
    [InlineData("Ду=65", 63.571, 63.571, 218, 85, 44.5, 44.5)]
    [InlineData("Ду=400", 103.571, 101.998, 800, 155, 212, 210.454)]
    [InlineData("Ду=350", 97.857, 96.37, 750, 145, 187, 185.637)]
    public void TheBoxOfWhatIsShownOfTheBodyAndTheRingIsTheBoxRevitGivesInEveryType(string type, double bodyX, double bodyY,
        double bodyTop, double ringHalf, double ringY, double ringZ)
    {
        var document = Valve.Value;
        int index = document.FamilyTypes!.Types.ToList().FindIndex(candidate => candidate.Name == type);

        var computed = ElementMeshes.ComputeFamilyType(document, index, smooth: true);

        Assert.Null(computed.Refusal);
        (double[] Min, double[] Max) Box(int id) => BoxOf(Assert.Single(computed.Elements!, element => element.ElementId == id));
        var (bodyMin, bodyMax) = Box(10164308);
        Assert.Equal(0, bodyMin[2], 1e-3);
        Assert.Equal(bodyTop, bodyMax[2], 1e-3);
        var (ringMin, ringMax) = Box(10164267);
        Assert.Equal(-ringHalf, ringMin[0], 1e-3);
        Assert.Equal(ringHalf, ringMax[0], 1e-3);
        foreach (int axis in new[] { 0, 1 })
        {
            Assert.Equal(-Math.Max(bodyX, bodyY), bodyMin[axis], 1e-3);
            Assert.Equal(Math.Max(bodyX, bodyY), bodyMax[axis], 1e-3);
        }
        foreach (int axis in new[] { 1, 2 })
        {
            Assert.Equal(-Math.Max(ringY, ringZ), ringMin[axis], 1e-3);
            Assert.Equal(Math.Max(ringY, ringZ), ringMax[axis], 1e-3);
        }
    }

    // The file Revit's answer was kept in, families/aquafix-valve.oracle.tsv of the fixture folder: the name of each type by its number,
    // and for each type and element the line "geometry TAB type TAB element id TAB faces TAB volume TAB box".
    private static (Dictionary<int, string> Names, Dictionary<(string Type, int Id), (double Volume, double[] Min, double[] Max)> Oracle) ReadOracle()
    {
        var names = new Dictionary<int, string>();
        var oracle = new Dictionary<(string Type, int Id), (double Volume, double[] Min, double[] Max)>();
        foreach (string line in File.ReadAllLines(TestFiles.FindRelative("families/aquafix-valve.oracle.tsv")))
        {
            string[] cells = line.Split('	');
            if (cells[0] == "type") names[int.Parse(cells[1], CultureInfo.InvariantCulture)] = cells[2];
            else if (cells[0] == "geometry")
            {
                var fields = cells.Skip(3).Select(cell => cell.Split('=', 2)).ToDictionary(pair => pair[0], pair => pair[1]);
                var box = fields["box"].Split(';').Select(corner => corner.Split(',')
                    .Select(value => double.Parse(value, CultureInfo.InvariantCulture)).ToArray()).ToArray();
                oracle[(names[int.Parse(cells[1], CultureInfo.InvariantCulture)], int.Parse(cells[2], CultureInfo.InvariantCulture))] =
                    (double.Parse(fields["volume"], CultureInfo.InvariantCulture), box[0], box[1]);
            }
        }
        return (names, oracle);
    }

    // The same, read from the file Revit's answer was kept in, families/aquafix-valve.oracle.tsv of the fixture folder: for each of the
    // 14 types a line "geometry TAB type TAB element id TAB faces TAB volume TAB box" of the body, the ring and the four flanges. The
    // volumes drawn are held to 1e-3 for the body and 1e-4 for the ring and the flanges; the boxes as in the two tests above and in
    // AquaFixFlangeTests: the ends of a flange to 1e-3 mm, its half-width along y and z not below Revit's and at most 1 % above it.
    [SkippableFact]
    public void WhatIsShownOfTheValveMatchesTheOracleFileInEveryType()
    {
        var (names, oracle) = ReadOracle();
        Assert.Equal(14, names.Count);

        var document = Valve.Value;
        var types = document.FamilyTypes!.Types.ToList();
        int compared = 0;
        foreach (string type in names.Values)
        {
            var computed = ElementMeshes.ComputeFamilyType(document, types.FindIndex(candidate => candidate.Name == type), smooth: true);
            Assert.Null(computed.Refusal);
            foreach (int id in new[] { 10164308, 10164267, 10164284, 10164292, 10164298, 10164299 })
            {
                var element = Assert.Single(computed.Elements!, candidate => candidate.ElementId == id);
                var (volume, revitMin, revitMax) = oracle[(type, id)];
                var (min, max) = BoxOf(element);
                string where = $"{type} {id}";
                double tolerance = id == 10164308 ? 1e-3 : 1e-4;
                Assert.True(Math.Abs(DrawnVolume(element) - volume) <= volume * tolerance, $"{where}: volume {DrawnVolume(element)} against Revit's {volume}");
                if (id == 10164308 || id == 10164267)
                {
                    // The body stands on z = 0 and the ring lies along x; across them the shape is the exact circle, as large as the larger
                    // of Revit's two half-widths.
                    int along = id == 10164267 ? 0 : 2;
                    int[] across = id == 10164267 ? [1, 2] : [0, 1];
                    Assert.True(Math.Abs(min[along] - revitMin[along]) <= 1e-3 && Math.Abs(max[along] - revitMax[along]) <= 1e-3, $"{where}: length");
                    double radius = across.Max(axis => revitMax[axis]);
                    foreach (int axis in across)
                        Assert.True(Math.Abs(max[axis] - radius) <= 1e-3 && Math.Abs(min[axis] + radius) <= 1e-3, $"{where}: half-width along {axis}");
                }
                else
                {
                    Assert.True(Math.Abs(min[0] - revitMin[0]) <= 1e-3 && Math.Abs(max[0] - revitMax[0]) <= 1e-3, $"{where}: ends");
                    foreach (int axis in new[] { 1, 2 })
                        Assert.True(max[axis] >= revitMax[axis] - 1e-3 && max[axis] <= revitMax[axis] * 1.01
                            && -min[axis] >= -revitMin[axis] - 1e-3 && -min[axis] <= -revitMin[axis] * 1.01, $"{where}: half-width along {axis}");
                }
                compared++;
            }
        }
        Assert.Equal(14 * 6, compared);
    }

    // Revit 2022 gives the faces of the combination of the valve (10164354: the stem, the collar and the bar of the handwheel) as
    // exact cylinders and planes, not as facets: its box is that of its own cut of the circle (the half-width of Ду=50 along y is
    // 99.466, the 18-gon of 101 along x), as for the body. What is shown of it is the circle cut into 720 facets, as the body is, with
    // corners on both axes: the larger of Revit's two half-widths on each, and Revit's height.
    [SkippableFact]
    public void TheCombinationOfTheValveIsShownAsRoundAsTheBodyInEveryType()
    {
        var (names, oracle) = ReadOracle();
        var document = Valve.Value;
        var types = document.FamilyTypes!.Types.ToList();
        foreach (string type in names.Values)
        {
            var computed = ElementMeshes.ComputeFamilyType(document, types.FindIndex(candidate => candidate.Name == type), smooth: true);
            Assert.Null(computed.Refusal);
            var combination = Assert.Single(computed.Elements!, candidate => candidate.ElementId == 10164354);
            var (_, revitMin, revitMax) = oracle[(type, 10164354)];
            var (min, max) = BoxOf(combination);
            double radius = Math.Max(revitMax[0], revitMax[1]);
            Assert.True(Math.Abs(min[2] - revitMin[2]) <= 1e-3 && Math.Abs(max[2] - revitMax[2]) <= 1e-3, $"{type}: height");
            foreach (int axis in new[] { 0, 1 })
                Assert.True(Math.Abs(max[axis] - radius) <= 1e-3 && Math.Abs(min[axis] + radius) <= 1e-3,
                    $"{type}: half-width along {axis} is {max[axis]}, the circle's is {radius}");
        }
    }

    // The saved type is the shape the file stores, and is shown as the others are: with the circles cut into 720 facets, so
    // that nothing changes in the look of a circle when the type changes.
    [SkippableFact]
    public void TheSavedTypeOfTheValveIsShownAsSmoothAsTheOtherTypes()
    {
        var document = Valve.Value;
        var result = RvtSceneReader.Read(document, ElementMeshes.Extract(document), new RvtSceneOptions { ModelKey = "valve.rfa" });
        var smooth = ElementMeshes.ComputeFamilyType(document, document.FamilyTypes!.CurrentIndex, smooth: true).Elements!;

        var geometries = result.Document.Geometries.ToDictionary(geometry => geometry.Id);
        foreach (int id in new[] { 10164267, 10164308, 10164354, 10164284, 10164292, 10164298, 10164299 })
        {
            int shown = result.Document.Instances.Where(instance => instance.ElementId == id)
                .Sum(instance => geometries[instance.GeometryId].Vertices.Count());
            int computed = smooth.Single(element => element.ElementId == id).Meshes.Sum(mesh => mesh.Positions.Length / 3);
            Assert.Equal(computed, shown);
            Assert.True(shown > 1000, $"{id} shows {shown} vertices");
        }
    }
}
