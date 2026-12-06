using System.Text.RegularExpressions;
using RvtIO.Ifc;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The faces of a family that belong to no Geometry node and to no solid (the open mesh of a lighting fixture) are written
/// in the current profile as a surface model beside the solids of the body; the legacy profile leaves them out.</summary>
public class IfcExporterOpenMeshTests
{
    /// <summary>A box of six faces (node 1, one closed solid), two triangles of no node, a face of node 2 that is in no solid and a
    /// triangle of no node that the visibility bits of its flags hide.</summary>
    private static Element MeshedProduct(bool withNodes = true)
    {
        double[][] corners = [[0, 0], [2, 0], [2, 1], [0, 1]];
        var faces = new List<GeoFace>
        {
            new() { Normal = [0, 0, -1], Origin = [0, 0, 0], OuterVertices = corners.AsEnumerable().Reverse().Select(p => new[] { p[0], p[1], 0.0 }).ToList() },
            new() { Normal = [0, 0, 1], Origin = [0, 0, 1], OuterVertices = corners.Select(p => new[] { p[0], p[1], 1.0 }).ToList() },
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
        if (withNodes) foreach (var face in faces) face.GeometryNode = 1;
        GeoFace Triangle(double x, int node, uint? flags) => new()
        {
            Normal = [0, 1, 0], Origin = [x, 0, 5], GeometryNode = node, GInfoFlags = flags,
            OuterVertices = [[x, 0, 5], [x + 0.25, 0, 5], [x, 0, 5.5]],
        };
        faces.Add(Triangle(0.0, 0, null));            // 6: loose
        faces.Add(Triangle(0.5, 0, 0x00088204u));     // 7: loose, no visibility bit
        faces.Add(Triangle(1.0, 2, null));            // 8: a node of its own that no solid holds
        faces.Add(Triangle(1.5, 0, 0x1E0u));          // 9: hidden
        return new Element
        {
            Id = 1, TypeId = 102, Name = "Pendant", CategoryId = -2001120, Category = "OST_LightingFixtures", References = [99],
            Geometry = new GeometryData
            {
                Faces = faces, BoundingBox = [0, 0, 0, 2, 1, 5.5],
                BrepSolids = [new GeoBrepSolid { FaceIndices = Enumerable.Range(0, 6).ToList(), IsClosed = true }],
            },
            BoundingBox = [0, 0, 0, 2, 1, 5.5], SerializedExportId = Guid.NewGuid(),
            Parameters = [new Parameter { Id = -1012100, StorageType = StorageType.Integer, Value = 99 }],
        };
    }

    private static string Export(IfcProfile profile, Element element)
    {
        var info = new RevitFileInfo();
        info.Elements.Add(element);
        string path = Path.Combine(Path.GetTempPath(), $"rvtio-openmesh-{Guid.NewGuid():N}.ifc");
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

    [Fact]
    public void LooseMeshFaces_AreTheVisibleFacesOfNoNodeAndNoSolid()
    {
        var geometry = MeshedProduct().Geometry!;

        Assert.Equal([6, 7], IfcExporter.LooseMeshFaces(geometry, Enumerable.Range(0, 10)));
        Assert.Equal([7], IfcExporter.LooseMeshFaces(geometry, [7, 3, 8, 9]));
        geometry.Faces[6].GeometryNode = 4;
        Assert.Equal([7], IfcExporter.LooseMeshFaces(geometry, Enumerable.Range(0, 10)));
    }

    [Fact]
    public void LooseMeshFaces_AreNoneWhenTheGeometryHasNoGeometryNodeAtAll()
    {
        var geometry = MeshedProduct(withNodes: false).Geometry!;
        foreach (var face in geometry.Faces) face.GeometryNode = 0;

        Assert.Empty(IfcExporter.LooseMeshFaces(geometry, Enumerable.Range(0, 10)));
    }

    [Fact]
    public void Current_WritesTheLooseFacesAsAFaceBasedSurfaceModelBesideTheSolid_AndDropsTheOthers()
    {
        string ifc = Export(IfcProfile.Current, MeshedProduct());

        // the solid stays its own Brep representation of six faces
        Assert.Matches(@"=IFCSHAPEREPRESENTATION\(#\d+,'Body','Brep',\(#\d+\)\);", ifc);
        var closed = Regex.Match(ifc, @"=IFCCLOSEDSHELL\(\(([^)]*)\)\)");
        Assert.True(closed.Success);
        Assert.Equal(6, closed.Groups[1].Value.Split(',').Length);
        // the surface model holds the two loose faces: not the face of the other node, not the hidden one
        Assert.Matches(@"=IFCSHAPEREPRESENTATION\(#\d+,'Body','SurfaceModel',\(#\d+\)\);", ifc);
        // (they share no vertex, so each is a connected face set of its own)
        var faceSets = Regex.Matches(ifc, @"=IFCCONNECTEDFACESET\(\(([^)]*)\)\)");
        Assert.Equal(2, faceSets.Count);
        Assert.Single(Regex.Matches(ifc, @"=IFCFACEBASEDSURFACEMODEL\("));
        Assert.DoesNotContain("IFCSHELLBASEDSURFACEMODEL(", ifc);
        Assert.DoesNotContain("IFCOPENSHELL(", ifc);
    }

    [Fact]
    public void Current_WritesOneConnectedFaceSetPerGroupOfFacesThatShareVertices_InOneSurfaceModel()
    {
        // the two loose triangles share no vertex: two face sets
        string apart = Export(IfcProfile.Current, MeshedProduct());
        var sets = Regex.Matches(apart, @"=IFCCONNECTEDFACESET\(\(([^)]*)\)\)");
        Assert.Equal(2, sets.Count);
        Assert.All(sets, set => Assert.Single(set.Groups[1].Value.Split(',')));
        var model = Regex.Match(apart, @"=IFCFACEBASEDSURFACEMODEL\(\(([^)]*)\)\)");
        Assert.Equal(2, model.Groups[1].Value.Split(',').Length);
        Assert.Single(Regex.Matches(apart, @"=IFCFACEBASEDSURFACEMODEL\("));

        // moved to share a corner they are one connected set
        var touching = MeshedProduct();
        touching.Geometry!.Faces[7].OuterVertices = [[0.25, 0, 5], [0.5, 0, 5], [0.25, 0, 5.5]];
        string joined = Export(IfcProfile.Current, touching);
        var one = Assert.Single(Regex.Matches(joined, @"=IFCCONNECTEDFACESET\(\(([^)]*)\)\)"));
        Assert.Equal(2, one.Groups[1].Value.Split(',').Length);
    }

    [Fact]
    public void ConnectedFaceGroups_ChainFacesThroughSharedVertices()
    {
        var geometry = MeshedProduct().Geometry!;
        geometry.Faces[8].OuterVertices = [[0.25, 0, 5], [0.4, 0, 5], [0.25, 0, 5.5]];   // touches 6 at one corner
        geometry.Faces[9].OuterVertices = [[0.4, 0, 5], [0.45, 0, 5], [0.4, 0, 5.5]];    // touches 8 only: chained to 6

        Assert.Equal([[6, 8, 9], [7]], IfcExporter.ConnectedFaceGroups(geometry, [9, 6, 7, 8]));
    }

    [Fact]
    public void Legacy_LeavesTheOpenMeshOut()
    {
        string ifc = Export(IfcProfile.Legacy, MeshedProduct());

        Assert.DoesNotContain("SURFACEMODEL(", ifc);
        Assert.DoesNotContain("'SurfaceModel'", ifc);
    }
}
