using System.Text.RegularExpressions;
using RvtIO.Ifc;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests;

/// <summary>A lighting fixture whose body is the representation map of its symbol keeps the Light Source solid of the instance in
/// the current profile: it is written as a Body representation of its own beside the mapped one (the legacy profile does not
/// write it); the Light Source of the symbol itself is part of the map and is not written a second time.</summary>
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

    private static string Export(IfcProfile profile, bool symbolHasLight)
    {
        var symbolGeometry = Box(0, 1);
        var instanceGeometry = Box(0, 1);
        instanceGeometry.ExactMappedInstances = [new GeoInstance { SymbolId = SymbolId, Transform = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0] }];
        var info = new RevitFileInfo();
        info.Elements.Add(new Element { Id = SymbolId, IsBlockOnly = true, Geometry = symbolGeometry, LightSourceGeometry = symbolHasLight ? Box(10, 2) : null });
        info.Elements.Add(new Element
        {
            Id = 602, TypeId = SymbolId, IsDiscovered = true, Name = "Pendant", CategoryId = -2001120, Category = "OST_LightingFixtures",
            References = [99], BoundingBox = [0, 0, 0, 2, 1, 1], Geometry = instanceGeometry, LightSourceGeometry = Box(20, 2),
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
        string ifc = Export(IfcProfile.Current, symbolHasLight: true);

        Assert.Single(Regex.Matches(ifc, @"=IFCMAPPEDITEM\("));
        // the symbol's body and its Light Source are the map; the instance adds nothing
        Assert.Equal(2, Solids(ifc));
        Assert.Matches(@"=IFCPRODUCTDEFINITIONSHAPE\('','',\(#\d+\)\);", ifc);
    }

    [Fact]
    public void Legacy_LeavesTheLightSourceOut()
    {
        string ifc = Export(IfcProfile.Legacy, symbolHasLight: false);

        Assert.Equal(1, Solids(ifc));
    }
}
