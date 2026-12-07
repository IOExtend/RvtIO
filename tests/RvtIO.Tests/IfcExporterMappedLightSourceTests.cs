using System.Text.RegularExpressions;
using RvtIO.Ifc;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests;

/// <summary>A lighting fixture whose body is the representation map of its symbol keeps the Light Source solid of the instance in
/// the current profile: it is written as a Body representation of its own beside the mapped one (the legacy profile does not
/// write it). The Light Source of the symbol itself is part of the map: a solid of the instance that is a copy of it, placed by
/// the transform of the map, is not written a second time; a solid that is not is written.</summary>
public class IfcExporterMappedLightSourceTests
{
    private const int SymbolId = 601;

    /// <summary>A closed box of six faces of one node whose lowest corner is at x = <paramref name="x"/>.</summary>
    private static GeometryData Box(double x, int node)
    {
        double[][] corners = [[x, 0], [x + 2, 0], [x + 2, 1], [x, 1]];
        var faces = new List<GeoFace>
        {
            new() { Normal = [0, 0, -1], Origin = [x, 0, 0], OuterVertices = corners.AsEnumerable().Reverse().Select(p => new[] { p[0], p[1], 0.0 }).ToList() },
            new() { Normal = [0, 0, 1], Origin = [x, 0, 1], OuterVertices = corners.Select(p => new[] { p[0], p[1], 1.0 }).ToList() },
        };
        for (int i = 0; i < 4; i++)
        {
            var p = corners[i]; var q = corners[(i + 1) % 4];
            double sx = q[0] - p[0], sy = q[1] - p[1], length = Math.Sqrt(sx * sx + sy * sy);
            faces.Add(new GeoFace
            {
                Normal = [sy / length, -sx / length, 0],
                OuterVertices = [[p[0], p[1], 0], [q[0], q[1], 0], [q[0], q[1], 1], [p[0], p[1], 1]],
            });
        }
        foreach (var face in faces) face.GeometryNode = node;
        return new GeometryData
        {
            Faces = faces, BoundingBox = [x, 0, 0, x + 2, 1, 1],
            BrepSolids = [new GeoBrepSolid { FaceIndices = Enumerable.Range(0, 6).ToList(), IsClosed = true }],
        };
    }

    private static string Export(IfcProfile profile, bool symbolHasLight, double instanceLightX = 20, double shiftX = 0)
    {
        var symbolGeometry = Box(0, 1);
        var instanceGeometry = Box(shiftX, 1);
        instanceGeometry.ExactMappedInstances = [new GeoInstance { SymbolId = SymbolId, Transform = [1, 0, 0, 0, 1, 0, 0, 0, 1, shiftX, 0, 0] }];
        var info = new RevitFileInfo();
        info.Elements.Add(new Element { Id = SymbolId, IsBlockOnly = true, Geometry = symbolGeometry, LightSourceGeometry = symbolHasLight ? Box(10, 2) : null });
        info.Elements.Add(new Element
        {
            Id = 602, TypeId = SymbolId, IsDiscovered = true, Name = "Pendant", CategoryId = -2001120, Category = "OST_LightingFixtures",
            References = [99], BoundingBox = [shiftX, 0, 0, shiftX + 2, 1, 1], Geometry = instanceGeometry, LightSourceGeometry = Box(instanceLightX, 2),
            SerializedExportId = Guid.NewGuid(),
            Parameters = [new Parameter { Id = -1012100, StorageType = StorageType.Integer, Value = 99 }],
        });
        string path = Path.Combine(Path.GetTempPath(), $"rvtio-mappedlight-{Guid.NewGuid():N}.ifc");
        try
        {
            new IfcExporter { Profile = profile }.Export(info, path);
            return File.ReadAllText(path);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    private static int Solids(string ifc) => Regex.Count(ifc, @"=IFC(EXTRUDEDAREASOLID|FACETEDBREP)\(");

    [Fact]
    public void Current_WritesTheLightSourceOfTheInstanceBesideTheMappedBody()
    {
        string ifc = Export(IfcProfile.Current, symbolHasLight: false);

        Assert.Single(Regex.Matches(ifc, @"=IFCMAPPEDITEM\("));
        // the box of the symbol and the box of the Light Source (x = 20 ft), each an extrusion
        Assert.Equal(2, Solids(ifc));
        Assert.Matches(@"=IFCPRODUCTDEFINITIONSHAPE\('','',\(#\d+,#\d+\)\);", ifc);
    }

    [Fact]
    public void Current_DoesNotWriteTheLightSourceOfTheSymbolTwice()
    {
        // the instance carries a copy of the symbol's Light Source (x = 10 ft) where the map places it
        string ifc = Export(IfcProfile.Current, symbolHasLight: true, instanceLightX: 10);

        Assert.Single(Regex.Matches(ifc, @"=IFCMAPPEDITEM\("));
        // the symbol's body and its Light Source are the map; the instance adds nothing
        Assert.Equal(2, Solids(ifc));
        Assert.Matches(@"=IFCPRODUCTDEFINITIONSHAPE\('','',\(#\d+\)\);", ifc);
    }

    [Fact]
    public void Current_WritesALightSourceOfTheInstanceThatIsNotACopyOfTheSymbols()
    {
        // the symbol's Light Source is at x = 10 ft, the instance's own at x = 20 ft: two solids
        string ifc = Export(IfcProfile.Current, symbolHasLight: true, instanceLightX: 20);

        Assert.Single(Regex.Matches(ifc, @"=IFCMAPPEDITEM\("));
        // the map holds the symbol's body and Light Source; the instance's Light Source goes beside it
        Assert.Equal(3, Solids(ifc));
        Assert.Matches(@"=IFCPRODUCTDEFINITIONSHAPE\('','',\(#\d+,#\d+\)\);", ifc);
        Assert.Contains("6096.", ifc);
    }

    [Theory]
    [InlineData(15, false)] // where the map places the symbol's Light Source: a copy
    [InlineData(10, true)]  // where the symbol holds it, but the map moves it 5 ft: not a copy
    public void Current_ComparesTheLightSourceOfTheInstanceWithTheSymbolsMovedByTheTransformOfTheMap(double instanceLightX, bool written)
    {
        string ifc = Export(IfcProfile.Current, symbolHasLight: true, instanceLightX: instanceLightX, shiftX: 5);

        Assert.Equal(written ? 3 : 2, Solids(ifc));
    }

    [Fact]
    public void LightSourceBesideMappedBody_LeavesOutOnlyThePlacedCopies()
    {
        var copy = Box(10, 2);
        var own = Box(20, 3);
        var both = IfcExporter.WithLightSource(copy, own);
        double[] identity = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0];

        var left = IfcExporter.LightSourceBesideMappedBody(both, [(Box(10, 2), identity)]);

        Assert.NotNull(left);
        Assert.Equal(6, left!.Faces.Count);
        Assert.All(left.Faces, face => Assert.All(face.OuterVertices!, point => Assert.InRange(point[0], 20, 22)));
        var solid = Assert.Single(left.BrepSolids!);
        Assert.Equal(Enumerable.Range(0, 6), solid.FaceIndices);
        Assert.Equal(new double[] { 20, 0, 0, 22, 1, 1 }, left.BoundingBox!);
        // nothing left out: the same object; everything left out: none
        Assert.Same(both, IfcExporter.LightSourceBesideMappedBody(both, [(null, identity), (Box(30, 2), identity)]));
        Assert.Null(IfcExporter.LightSourceBesideMappedBody(copy, [(Box(10, 2), identity)]));
    }

    [Fact]
    public void Legacy_LeavesTheLightSourceOut()
    {
        string ifc = Export(IfcProfile.Legacy, symbolHasLight: false);

        Assert.Equal(1, Solids(ifc));
    }
}
