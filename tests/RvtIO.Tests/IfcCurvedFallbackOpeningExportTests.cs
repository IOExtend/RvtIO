using System.Globalization;
using System.Text.RegularExpressions;
using RvtIO.Ifc;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests;

public class IfcCurvedFallbackOpeningExportTests
{
    private const double MmPerFoot = 304.8;

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false, 3.0)]
    [InlineData(IfcSchema.Ifc2x3, true, 3.0)]
    [InlineData(IfcSchema.Ifc4, false, 3.0)]
    [InlineData(IfcSchema.Ifc2x3, false, 3.01)]
    [InlineData(IfcSchema.Ifc4, false, 3.01)]
    [InlineData(IfcSchema.Ifc2x3, false, 3.0, true)]
    [InlineData(IfcSchema.Ifc4, false, 3.0, true)]
    public void CurvedFallback_ExportsAThroughOpeningWithItsPlacementQuantitiesAndAssociations(
        IfcSchema schema, bool legacyAxes, double hardwareHeight, bool trim = false)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        new IfcExporter { Schema = schema, OpeningQuantitiesSwapped = legacyAxes, LengthUnit = IfcUnitFamily.Millimetre }
            .Export(Model(hardwareHeight, trim), output);
        var w = ReadStep(output.ToString());
        var entities = Enumerable.Range(0, w.EntityCount).Select(w.EntityAt).ToArray();
        var index = Enumerable.Range(0, w.EntityCount).ToDictionary(i => w.EntityAt(i).Id);
        static int Id(string reference) => int.Parse(reference[1..], CultureInfo.InvariantCulture);
        string[] Args(string reference) => IfcExporter.SplitStepArguments(w.EntityAt(index[Id(reference)]).Args);
        string[] Lists(string list) => IfcExporter.SplitStepArguments(list[1..^1]);
        double[] Point(string reference) => Lists(w.EntityAt(index[Id(reference)]).Args)
            .Select(s => double.Parse(s, CultureInfo.InvariantCulture)).ToArray();
        (double[] Origin, double[] X) Placement(string reference)
        {
            var local = Args(reference);
            var frame = Args(local[1]);
            var point = Point(frame[0]);
            var x = frame[2] == "$" ? new double[] { 1, 0, 0 } : Point(frame[2]);
            if (local[0] == "$") return (point, x);
            var (p, u) = Placement(local[0]);
            return (InFrame(point, p, u), InFrame(x, [0, 0, 0], u));
        }
        static double[] InFrame(double[] p, double[] origin, double[] x) =>
            [origin[0] + x[0] * p[0] - x[1] * p[1], origin[1] + x[1] * p[0] + x[0] * p[1], origin[2] + p[2]];
        string[] Relation(string name, Predicate<string[]> where) =>
            Assert.Single(entities.Where(e => e.Type == name).Select(e => IfcExporter.SplitStepArguments(e.Args)), where);
        Dictionary<string, double> Quantities(string product) => entities
            .Where(e => e.Type == "IFCRELDEFINESBYPROPERTIES")
            .Select(e => IfcExporter.SplitStepArguments(e.Args))
            .Where(a => Lists(a[4]).Contains(product) && w.EntityAt(index[Id(a[5])]).Type == "IFCELEMENTQUANTITY")
            .SelectMany(a => Lists(Args(a[5])[5]))
            .Where(r => w.EntityAt(index[Id(r)]).Type == "IFCQUANTITYLENGTH")
            .Select(Args).ToDictionary(a => a[0].Trim('\''), a => double.Parse(a[3], CultureInfo.InvariantCulture) / MmPerFoot);

        var opening = Assert.Single(entities, e => e.Type == "IFCOPENINGELEMENT");
        var wall = Assert.Single(entities, e => e.Type is "IFCWALLSTANDARDCASE" or "IFCWALL");
        var door = Assert.Single(entities, e => e.Type == "IFCDOOR");
        string opRef = $"#{opening.Id}", wallRef = $"#{wall.Id}", doorRef = $"#{door.Id}";
        Assert.Equal(wallRef, Relation("IFCRELVOIDSELEMENT", a => a[5] == opRef)[4]);
        Assert.Equal(doorRef, Relation("IFCRELFILLSELEMENT", a => a[4] == opRef)[5]);
        var openingArgs = Args(opRef);
        var (origin, tangent) = Placement(openingArgs[5]);
        Assert.Equal(6, origin[0] / MmPerFoot, 6);
        Assert.Equal(8, origin[1] / MmPerFoot, 6);
        Assert.Equal(1, origin[2] / MmPerFoot, 6);
        Assert.Equal(-0.8, tangent[0], 9);
        Assert.Equal(0.6, tangent[1], 9);
        var box = Assert.IsType<IfcExporter.ProfileExtrusion>(IfcExporter.ReadBodyExtrusionCurrent(w, index, openingArgs[6], readProfileOrigin: true));
        Assert.True(box.Rectangle);
        Assert.Equal(4, box.ExtentX / MmPerFoot, 6);
        Assert.Equal(7, box.Depth / MmPerFoot, 6);

        var wallArgs = Args(wallRef);
        var wallBody = Assert.IsType<IfcExporter.ProfileExtrusion>(IfcExporter.ReadBodyExtrusionCurrent(w, index, wallArgs[6], readProfileOrigin: true));
        Assert.False(wallBody.Rectangle);
        Assert.Equal(10, wallBody.Depth / MmPerFoot, 6);
        var (wallOrigin, wallX) = Placement(wallArgs[5]);
        var footprint = Assert.IsAssignableFrom<IReadOnlyList<double[]>>(wallBody.Loop)
            .Select(p => InFrame(p.Select((v, i) => v + wallBody.ProfileOrigin![i]).ToArray(), wallOrigin, wallX))
            .Select(p => ((p[0] - origin[0]) / MmPerFoot, (p[1] - origin[1]) / MmPerFoot))
            .Select(p => (Along: -0.8 * p.Item1 + 0.6 * p.Item2, Radial: 0.6 * p.Item1 + 0.8 * p.Item2)).ToArray();
        var radial = new List<double>();
        // Clip the actual emitted wall footprint to the cutter's tangent span. The extrema
        // are at vertices or intersections with one of the two sides of the cutter.
        for (int i = 0; i < footprint.Length; i++)
        {
            var a = footprint[i];
            var b = footprint[(i + 1) % footprint.Length];
            if (Math.Abs(a.Along) <= 2) radial.Add(a.Radial);
            foreach (double boundary in new[] { -2.0, 2.0 })
                if (Math.Min(a.Along, b.Along) < boundary && boundary < Math.Max(a.Along, b.Along))
                    radial.Add(a.Radial + (b.Radial - a.Radial) * (boundary - a.Along) / (b.Along - a.Along));
        }
        Assert.True(radial.Min() < -0.6 && radial.Max() > 0.45, "The emitted wall must cross both faces of the original cutter.");
        double radialCentre = -box.ProfileOrigin![1] / MmPerFoot;
        double halfDepth = box.ExtentY / (2 * MmPerFoot);
        Assert.True(radialCentre - halfDepth < radial.Min(), "The emitted cutter misses part of the inner wall face.");
        Assert.True(radialCentre + halfDepth > radial.Max(), "The emitted cutter misses part of the outer wall face.");
        Assert.True(radialCentre - halfDepth < Math.Sqrt(9.5 * 9.5 - 2 * 2) - 10);
        Assert.True(radialCentre + halfDepth > 0.5);

        var q = Quantities(opRef);
        Assert.Equal(4, q["Width"], 6);
        Assert.Equal(legacyAxes ? 1 : 7, q["Height"], 6);
        Assert.True(box.ExtentY / MmPerFoot > 1);
        Assert.Equal(legacyAxes ? 7 : 1, q["Depth"], 6); // the thickness of the wall, not of the deeper cutter
        Assert.Equal(4, Quantities(doorRef)["Width"], 6);
        string type = Relation("IFCRELDEFINESBYTYPE", a => Lists(a[4]).Contains(doorRef))[5];
        Assert.Equal(schema == IfcSchema.Ifc4 ? "IFCDOORTYPE" : "IFCDOORSTYLE", w.EntityAt(index[Id(type)]).Type);
        Assert.Equal("'Four foot leaf'", Args(type)[2]);
        string material = Relation("IFCRELASSOCIATESMATERIAL", a => Lists(a[4]).Contains(type))[5];
        if (trim)
        {
            Assert.Equal("IFCMATERIALLIST", w.EntityAt(index[Id(material)]).Type);
            material = Assert.Single(Lists(Args(material)[0]).Distinct());
        }
        Assert.Equal("'Test timber'", Args(material)[0]);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void CurvedFallback_OmitsUnmeasuredNetWallQuantitiesButKeepsGrossQuantities(IfcSchema schema)
    {
        var exporter = new IfcExporter { Schema = schema, LengthUnit = IfcUnitFamily.Metre };
        var cut = ExportWallQuantities(withDoor: true);
        var uncut = ExportWallQuantities(withDoor: false);
        foreach (string name in new[] { "GrossVolume", "GrossSideArea", "GrossFootprintArea" })
        {
            Assert.True(uncut[name] > 0);
            Assert.Equal(uncut[name], cut[name]);
        }
        foreach (string name in new[] { "NetVolume", "NetSideArea" })
        {
            Assert.True(uncut[name] > 0);
            Assert.DoesNotContain(name, cut.Keys);
        }

        Dictionary<string, double> ExportWallQuantities(bool withDoor)
        {
            var info = Model();
            if (!withDoor) info.Elements.RemoveAll(e => e.CategoryId == -2000023);
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            exporter.Export(info, output);
            var w = ReadStep(output.ToString());
            var rows = Enumerable.Range(0, w.EntityCount).Select(w.EntityAt).ToArray();
            Assert.Equal(withDoor, rows.Any(e => e.Type == "IFCRELVOIDSELEMENT"));
            var wall = Assert.Single(rows, e => e.Type is "IFCWALLSTANDARDCASE" or "IFCWALL");
            var byRef = rows.ToDictionary(e => $"#{e.Id}");
            return rows.Where(e => e.Type == "IFCRELDEFINESBYPROPERTIES")
                .Select(e => IfcExporter.SplitStepArguments(e.Args))
                .Where(a => a[4] == $"(#{wall.Id})" && byRef[a[5]].Type == "IFCELEMENTQUANTITY")
                .SelectMany(a => IfcExporter.SplitStepArguments(IfcExporter.SplitStepArguments(byRef[a[5]].Args)[5][1..^1]))
                .Select(r => IfcExporter.SplitStepArguments(byRef[r].Args))
                .ToDictionary(a => a[0].Trim('\''), a => double.Parse(a[3], CultureInfo.InvariantCulture));
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void CurvedFallback_WithoutAStoredWidthWritesNoOpening(IfcSchema schema, bool approximate)
    {
        var info = Model();
        var door = info.Elements.Single(e => e.CategoryId == -2000023 && e.Geometry != null);
        if (approximate)
            door.Parameters.Single(p => p.Id == -1001301).IsApproximate = true;
        else
            door.Parameters = [.. door.Parameters.Where(p => p.Id != -1001301)];
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        new IfcExporter { Schema = schema, LengthUnit = IfcUnitFamily.Millimetre }.Export(info, output);
        Assert.Contains("IFCDOOR(", output.ToString());
        Assert.DoesNotContain("IFCOPENINGELEMENT(", output.ToString());
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void CurvedFallback_WithoutAStoredHeightUsesDecodedExtent(IfcSchema schema, bool unset)
    {
        var info = Model();
        var door = info.Elements.Single(e => e.CategoryId == -2000023 && e.Geometry != null);
        if (unset)
            door.Parameters.Single(p => p.Id == -1001300).Value = 1e30;
        else
            door.Parameters = [.. door.Parameters.Where(p => p.Id != -1001300)];

        using var output = new StringWriter(CultureInfo.InvariantCulture);
        new IfcExporter { Schema = schema, LengthUnit = IfcUnitFamily.Millimetre }.Export(info, output);
        var w = ReadStep(output.ToString());
        var rows = Enumerable.Range(0, w.EntityCount).Select(w.EntityAt).ToArray();
        var index = Enumerable.Range(0, w.EntityCount).ToDictionary(i => w.EntityAt(i).Id);
        var byRef = rows.ToDictionary(e => $"#{e.Id}");
        var opening = Assert.Single(rows, e => e.Type == "IFCOPENINGELEMENT");
        string[] Args(string reference) => IfcExporter.SplitStepArguments(byRef[reference].Args);
        var solid = Assert.IsType<IfcExporter.ProfileExtrusion>(IfcExporter.ReadBodyExtrusionCurrent(
            w, index, IfcExporter.SplitStepArguments(opening.Args)[6], readProfileOrigin: true));
        Assert.Equal(7, solid.Depth / MmPerFoot, 6);
        var quantityRef = Assert.Single(rows.Where(e => e.Type == "IFCRELDEFINESBYPROPERTIES")
            .Select(e => IfcExporter.SplitStepArguments(e.Args)),
            a => a[4] == $"(#{opening.Id})" && byRef[a[5]].Type == "IFCELEMENTQUANTITY")[5];
        var height = Assert.Single(IfcExporter.SplitStepArguments(Args(quantityRef)[5][1..^1])
            .Select(Args), a => a[0] == "'Height'");
        Assert.Equal(7, double.Parse(height[3], CultureInfo.InvariantCulture) / MmPerFoot, 6);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void CurvedFallback_WithoutAVerifiedCentreWritesNoOpening(IfcSchema schema, bool offCentre)
    {
        var info = Model();
        var door = info.Elements.Single(e => e.CategoryId == -2000023 && e.Geometry != null);
        if (offCentre)
            door.Transform!.Origin = [6.4, 7.7, 1]; // same leaf, with the insertion 0.5 ft along its width
        else
            door.Transform = null;
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        new IfcExporter { Schema = schema, LengthUnit = IfcUnitFamily.Millimetre }.Export(info, output);
        Assert.Contains("IFCDOOR(", output.ToString());
        Assert.DoesNotContain("IFCOPENINGELEMENT(", output.ToString());
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, 13.5, 0, false, false)]
    [InlineData(IfcSchema.Ifc4, 13.5, 0, false, false)]
    [InlineData(IfcSchema.Ifc2x3, 13.5, 0, true, false)]
    [InlineData(IfcSchema.Ifc4, 13.5, 0, true, false)]
    [InlineData(IfcSchema.Ifc2x3, 10.25, 8, true, false)]
    [InlineData(IfcSchema.Ifc4, 10.25, 8, true, false)]
    [InlineData(IfcSchema.Ifc2x3, 10.75, 0, true, false)]
    [InlineData(IfcSchema.Ifc4, 10.75, 0, true, false)]
    [InlineData(IfcSchema.Ifc2x3, 10.25, 0, false, false)]
    [InlineData(IfcSchema.Ifc4, 10.25, 0, false, false)]
    [InlineData(IfcSchema.Ifc2x3, 10.25, 0, true, true)]
    [InlineData(IfcSchema.Ifc4, 10.25, 0, true, true)]
    public void CurvedFallback_SecondaryWallRequiresCutEvidenceAndPositiveOverlap(
        IfcSchema schema, double radius, double baseZ, bool hasCutEvidence, bool expectCut)
    {
        var info = Model();
        AddSecondaryWall(info, radius, baseZ, hasCutEvidence);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        new IfcExporter { Schema = schema, LengthUnit = IfcUnitFamily.Metre }.Export(info, output);
        var w = ReadStep(output.ToString());
        var entities = Enumerable.Range(0, w.EntityCount).Select(w.EntityAt).ToArray();
        var walls = entities.Where(e => e.Type is "IFCWALL" or "IFCWALLSTANDARDCASE")
            .ToDictionary(e => IfcExporter.SplitStepArguments(e.Args)[7], e => $"#{e.Id}");
        Assert.Equal(2, walls.Count);
        var voids = entities.Where(e => e.Type == "IFCRELVOIDSELEMENT").Select(e => IfcExporter.SplitStepArguments(e.Args)).ToArray();
        var primary = Assert.Single(voids, a => a[4] == walls["'40'"]);
        var fill = Assert.Single(entities, e => e.Type == "IFCRELFILLSELEMENT");
        Assert.Equal(primary[5], IfcExporter.SplitStepArguments(fill.Args)[4]);
        string secondary = walls["'50'"];
        Assert.Equal(expectCut, voids.Any(a => a[4] == secondary));
        var quantities = entities.Where(e => e.Type == "IFCELEMENTQUANTITY").ToDictionary(e => $"#{e.Id}");
        var quantityRefs = entities.Where(e => e.Type == "IFCRELDEFINESBYPROPERTIES")
            .Select(e => IfcExporter.SplitStepArguments(e.Args))
            .Where(a => a[4] == $"({secondary})" && quantities.ContainsKey(a[5]))
            .SelectMany(a => IfcExporter.SplitStepArguments(IfcExporter.SplitStepArguments(quantities[a[5]].Args)[5][1..^1]))
            .ToHashSet();
        Assert.Equal(!expectCut, entities.Any(e => quantityRefs.Contains($"#{e.Id}")
            && e.Type == "IFCQUANTITYVOLUME" && IfcExporter.SplitStepArguments(e.Args)[0] == "'NetVolume'"));
    }

    private static void AddSecondaryWall(RevitFileInfo info, double radius, double baseZ, bool hasCutEvidence)
    {
        var (geometry, wall) = IfcExporterCurrentArcWallTests.ArcWall(radius, 1, 10);
        double[] Raise(double[] p) => [p[0], p[1], p[2] + baseZ];
        foreach (var face in geometry.Faces)
        {
            face.Origin = Raise(face.Origin);
            face.OuterVertices = face.OuterVertices!.Select(Raise).ToList();
            if (face.MeshArcs != null)
                face.MeshArcs = face.MeshArcs.Select(a => a.Transformed(Raise, p => p, 1)).ToList();
            if (face.AnalyticCylinderOrigin != null) face.AnalyticCylinderOrigin = Raise(face.AnalyticCylinderOrigin);
        }
        wall.Location!.ArcCenter = Raise(wall.Location.ArcCenter!);
        wall.Location.StartPoint = Raise(wall.Location.StartPoint);
        wall.Location.EndPoint = Raise(wall.Location.EndPoint);
        geometry.BoundingBox = [0, -0.01, baseZ, radius + 0.5, radius + 0.5, baseZ + 10];
        geometry.BrepSolids = [new GeoBrepSolid { IsClosed = true, FaceIndices = [0, 1, 2, 3, 4, 5] }];
        wall.Id = 50;
        wall.BoundingBox = geometry.BoundingBox;
        wall.IsDiscovered = true;
        wall.CategoryId = -2000011;
        wall.Category = "OST_Walls";
        wall.References = [41, 99];
        wall.Parameters = info.Elements.Single(e => e.Id == 40).Parameters.ToList();
        if (hasCutEvidence) wall.CuttingElementIds = [41];
        info.Elements.Add(wall);
    }

    private static StepWriter ReadStep(string text)
    {
        var w = new StepWriter();
        foreach (Match row in Regex.Matches(text, @"^#(\d+)=(\w+)\((.*)\);\r?$", RegexOptions.Multiline))
            w.AddWithId(int.Parse(row.Groups[1].Value), row.Groups[2].Value, row.Groups[3].Value);
        return w;
    }

    private static RevitFileInfo Model(double hardwareHeight = 3.0, bool trim = false)
    {
        const int phaseId = 99, typeId = 42, materialId = 43;
        var (geometry, wall) = IfcExporterCurrentArcWallTests.ArcWall(radius: 10, thickness: 1, height: 10);
        geometry.BoundingBox = [0, -0.01, 0, 10.5, 10.5, 10]; // Legacy fallback selects the longer Y axis.
        geometry.BrepSolids = [new GeoBrepSolid { IsClosed = true, FaceIndices = [0, 1, 2, 3, 4, 5] }];
        wall.BoundingBox = geometry.BoundingBox;
        wall.IsDiscovered = true;
        wall.CategoryId = -2000011;
        wall.Category = "OST_Walls";
        wall.References = [phaseId];
        wall.Parameters = [Ref(-1012100, phaseId), Length(-1001000, 1)];
        var doorGeometry = IfcExporterOpeningElementCommonPropertySetTests.BoxGeometry(-2, -0.25, 0, 2, 0.25, 7);
        if (trim)
        {
            var trimGeometry = IfcExporterOpeningElementCommonPropertySetTests.BoxGeometry(2.1, -0.1, 0, 3, 0.1, 7);
            doorGeometry.BrepSolids!.Add(new GeoBrepSolid { IsClosed = true, FaceIndices = [6, 7, 8, 9, 10, 11] });
            doorGeometry.Faces.AddRange(trimGeometry.Faces);
        }
        // X is tangent, Y is outward radial, so the rotated basis has determinant -1.
        double[] Place(double[] p) => [6 - 0.8 * p[0] + 0.6 * p[1], 8 + 0.6 * p[0] + 0.8 * p[1], 1 + p[2]];
        foreach (var face in doorGeometry.Faces)
        {
            face.OuterVertices = face.OuterVertices!.Select(Place).Reverse().ToList();
            face.RenderStyleId = materialId;
        }
        doorGeometry.BoundingBox = trim ? [3.54, 6.6, 1, 7.75, 9.88, 8] : [4.25, 6.6, 1, 7.75, 9.4, 8];
        var door = new Element
        {
            Id = 41, TypeId = typeId, NativeMasterSymbolId = typeId, HostId = wall.Id, SerializedHostId = wall.Id,
            IsDiscovered = true, CategoryId = -2000023, Category = "OST_Doors",
            Name = "Four foot leaf", FamilyName = "Test door", References = [wall.Id, phaseId],
            Transform = new InstanceTransform { Origin = [6, 8, 1], BasisX = [-0.8, 0.6, 0], BasisY = [0.6, 0.8, 0], BasisZ = [0, 0, 1] },
            Geometry = doorGeometry, BoundingBox = doorGeometry.BoundingBox,
            Parameters = [Ref(-1012100, phaseId), new Parameter { Id = -1002050, Value = typeId, StorageType = StorageType.ElementId,
                Definition = new Definition { Name = "ELEM_TYPE_PARAM" } }, Length(-1001301, 4), Length(-1001300, 7),
                new Parameter { Id = 900001, Value = hardwareHeight, StorageType = StorageType.Double,
                    SpecType = "autodesk.spec.aec:length-2.0.0", Definition = new Definition { Name = "Hardware mounting height" } }],
        };
        var type = new Element { Id = typeId, Name = door.Name, FamilyName = door.FamilyName, CategoryId = door.CategoryId,
            Parameters = [new Parameter { Id = -1002107, Value = materialId, StorageType = StorageType.ElementId,
                Definition = new Definition { Name = "MATERIAL_ID_PARAM" } }] };
        var material = new Element { Id = materialId, TypeId = -1, IsBlockOnly = true, Name = "Test timber",
            CategoryId = -2000700, Category = "OST_Materials", SerializedMaterialName = "Test timber" };
        var info = new RevitFileInfo();
        info.Elements.AddRange([wall, door, type, material]);
        return info;

        static Parameter Ref(int id, int value) => new() { Id = id, Value = value, StorageType = StorageType.ElementId };
        static Parameter Length(int id, double value) => new() { Id = id, Value = value, StorageType = StorageType.Double };
    }
}
