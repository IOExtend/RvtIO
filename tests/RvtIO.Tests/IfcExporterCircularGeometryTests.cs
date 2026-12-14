using RvtIO.Ifc;
using RvtIO.Model;
using RvtIO.Parsing;
using System.Text.RegularExpressions;
using Xunit;

namespace RvtIO.Tests;

public class IfcExporterCircularGeometryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnalyticCylinderProvenance_RecoversExactCircularExtrusion(bool archiveFaces)
    {
        GeometryData geometry = CircularPrism(includeAnalyticProvenance: true);
        using var scratch = new MemoryStream();
        if (archiveFaces)
            new GeometryFaceStore(new PartitionChunks.Backing(scratch)).ArchiveForExport(new Element { Geometry = geometry });
        var sourceFaces = geometry.ReadFaces;

        Assert.True(IfcExporter.TryGetExactCircularExtrusion(
            geometry, out var extrusion));
        Assert.Same(sourceFaces, geometry.ReadFaces);
        Assert.Equal(0.25, extrusion.RadiusFt, 10);
        Assert.Equal(4, extrusion.LengthFt, 10);
        Assert.Equal([0, -2, 0.5], extrusion.StartCentreFt);
        Assert.Equal([0, 1, 0], extrusion.Axis);
        Assert.Equal([1, 0, 0], extrusion.ProfileX);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RegularPolygonWithoutAnalyticProvenance_RemainsFaceted(bool archiveFaces)
    {
        GeometryData geometry = CircularPrism(includeAnalyticProvenance: false);

        using var scratch = new MemoryStream();
        if (archiveFaces)
            new GeometryFaceStore(new PartitionChunks.Backing(scratch)).ArchiveForExport(new Element { Geometry = geometry });
        var sourceFaces = geometry.ReadFaces;

        Assert.False(IfcExporter.TryGetExactCircularExtrusion(
            geometry, out _));
        Assert.Same(sourceFaces, geometry.ReadFaces);
    }

    [Fact]
    public void CircularExtrusionRequiresEveryFaceButAcceptsRepeatedUnorderedIndices()
    {
        var geometry = CircularPrism(includeAnalyticProvenance: true);
        var solid = geometry.BrepSolids![0];
        var count = geometry.Faces.Count;
        solid.FaceIndices = FaceIndexList.Run(1, count);
        Assert.False(IfcExporter.TryGetExactCircularExtrusion(geometry, out _));
        solid.FaceIndices = FaceIndexList.Run(0, count);
        Assert.True(IfcExporter.TryGetExactCircularExtrusion(geometry, out _));
        solid.FaceIndices.Add(0);
        Assert.True(IfcExporter.TryGetExactCircularExtrusion(geometry, out _));
        solid.FaceIndices[1] = 0;
        Assert.False(IfcExporter.TryGetExactCircularExtrusion(geometry, out _));
        solid.FaceIndices[1] = 1;
        solid.FaceIndices[count] = -1;
        Assert.False(IfcExporter.TryGetExactCircularExtrusion(geometry, out _));
        solid.FaceIndices[count] = count;
        Assert.False(IfcExporter.TryGetExactCircularExtrusion(geometry, out _));
    }

    [Fact]
    public void NonAnalyticArchiveCanBeRejectedWithoutReadingItsPages()
    {
        var geometry = CircularPrism(includeAnalyticProvenance: false);
        using (var scratch = new MemoryStream())
            new GeometryFaceStore(new PartitionChunks.Backing(scratch)).ArchiveForExport(new Element { Geometry = geometry });

        Assert.False(IfcExporter.TryGetExactCircularExtrusion(geometry, out _));
        geometry.Faces = CircularPrism(includeAnalyticProvenance: true).Faces;
        Assert.True(IfcExporter.TryGetExactCircularExtrusion(geometry, out _));
    }

    [Fact]
    public void AnalyticCylinderWithIncompleteCapTopology_RemainsFaceted()
    {
        GeometryData geometry = CircularPrism(includeAnalyticProvenance: true);
        geometry.BrepSolids![0].FaceIndices.RemoveAt(
            geometry.BrepSolids[0].FaceIndices.Count - 1);

        Assert.False(IfcExporter.TryGetExactCircularExtrusion(
            geometry, out _));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TriangulatedTwoSegmentCylinderWithProvenance_RecoversCircularExtrusion(bool archiveFaces)
    {
        GeometryData geometry = TriangulatedTwoSegmentCylinder(includeAnalyticProvenance: true);

        using var scratch = new MemoryStream();
        if (archiveFaces)
            new GeometryFaceStore(new PartitionChunks.Backing(scratch)).ArchiveForExport(new Element { Geometry = geometry });
        var sourceFaces = geometry.ReadFaces;

        Assert.True(IfcExporter.TryGetExactCircularExtrusion(
            geometry, out var extrusion));
        Assert.Same(sourceFaces, geometry.ReadFaces);
        Assert.Equal(0.25, extrusion.RadiusFt, 10);
        Assert.Equal(4, extrusion.LengthFt, 10);
        Assert.Equal([0, -2, 0.5], extrusion.StartCentreFt);
        Assert.Equal([0, 1, 0], extrusion.Axis);
        Assert.Equal([1, 0, 0], extrusion.ProfileX);
    }

    [Fact]
    public void TriangulatedTwoSegmentPrismWithoutProvenance_RemainsFaceted()
    {
        GeometryData geometry = TriangulatedTwoSegmentCylinder(includeAnalyticProvenance: false);

        Assert.False(IfcExporter.TryGetExactCircularExtrusion(
            geometry, out _));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TriangulatedCylinderWithMissingCapTriangle_RemainsFaceted(bool archiveFaces)
    {
        GeometryData geometry = TriangulatedTwoSegmentCylinder(includeAnalyticProvenance: true);
        geometry.Faces.RemoveAt(geometry.Faces.Count - 1);
        geometry.BrepSolids![0].FaceIndices.RemoveAt(geometry.BrepSolids[0].FaceIndices.Count - 1);

        using var scratch = new MemoryStream();
        if (archiveFaces)
            new GeometryFaceStore(new PartitionChunks.Backing(scratch)).ArchiveForExport(new Element { Geometry = geometry });
        var sourceFaces = geometry.ReadFaces;

        Assert.False(IfcExporter.TryGetExactCircularExtrusion(
            geometry, out _));
        Assert.Same(sourceFaces, geometry.ReadFaces);
    }

    [Fact]
    public void TriangulatedTwoSegmentCylinder_ExportsCircleSweptSolidAndFacetedWithoutProvenance()
    {
        Assert.Equal((1, 0), ExportMappedCounts(TriangulatedTwoSegmentCylinder(true)));
        Assert.Equal((0, 1), ExportMappedCounts(TriangulatedTwoSegmentCylinder(false)));
    }

    [Fact]
    public void TriangulatedCylinderSymbol_InTheLegacyProfile_StaysAFacetedBrep()
    {
        Assert.Equal((0, 1), ExportMappedCounts(TriangulatedTwoSegmentCylinder(true), IfcProfile.Legacy));
    }

    [Fact]
    public void TriangulatedCylinderColumnWithoutMappedInstances_ExportsCircleSweptSolid()
    {
        string ifc = ExportDirectColumn(TriangulatedTwoSegmentCylinder(true), IfcProfile.Current);

        Assert.Contains("=IFCCOLUMN(", ifc);
        Assert.Single(Regex.Matches(ifc, "=IFCEXTRUDEDAREASOLID\\("));
        Assert.DoesNotContain("=IFCFACETEDBREP(", ifc);
        // the profile is named after the type, as Revit names the profile of a round column
        Assert.Single(Regex.Matches(ifc, "=IFCCIRCLEPROFILEDEF\\(\\.AREA\\.,'[^']+',"));
        Assert.DoesNotContain("=IFCCIRCLEPROFILEDEF(.AREA.,$,", ifc);
    }

    [Fact]
    public void MappedQuadCylinderProxy_InTheLegacyProfile_KeepsAnUnnamedCircleProfile()
    {
        string legacy = ExportMappedQuadCylinder(IfcProfile.Legacy);

        Assert.Contains("=IFCBUILDINGELEMENTPROXY(", legacy);
        Assert.Single(Regex.Matches(legacy, "=IFCCIRCLEPROFILEDEF\\(\\.AREA\\.,\\$,"));
        // and the current profile names it, as Revit names the profile of a mapped round symbol
        string current = ExportMappedQuadCylinder(IfcProfile.Current);
        Assert.Single(Regex.Matches(current, "=IFCCIRCLEPROFILEDEF\\(\\.AREA\\.,'[^']+',"));
    }

    private static string ExportMappedQuadCylinder(IfcProfile profile)
    {
        const int symbolId = 201;
        GeometryData instanceGeometry = CircularPrism(includeAnalyticProvenance: true);
        instanceGeometry.ExactMappedInstances =
            [new GeoInstance { SymbolId = symbolId, Transform = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0] }];
        var info = new RevitFileInfo();
        info.Elements.Add(new Element { Id = symbolId, IsBlockOnly = true, Geometry = CircularPrism(includeAnalyticProvenance: true) });
        info.Elements.Add(new Element
        {
            Id = 202,
            TypeId = symbolId,
            IsDiscovered = true,
            CategoryId = -2000340,
            Category = "OST_GenericModel",
            Name = "Mapped analytic cylinder",
            References = [3],
            Parameters = [new Parameter { Id = -1012100, StorageType = StorageType.ElementId, Value = 3 }],
            BoundingBox = instanceGeometry.BoundingBox,
            Geometry = instanceGeometry,
        });
        string path = Path.Combine(Path.GetTempPath(), $"revitreader-mapped-quad-{Guid.NewGuid():N}.ifc");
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
    public void TriangulatedCylinderColumnWithoutMappedInstances_InTheLegacyProfile_StaysAFacetedBrep()
    {
        string ifc = ExportDirectColumn(TriangulatedTwoSegmentCylinder(true), IfcProfile.Legacy);

        Assert.DoesNotContain("=IFCEXTRUDEDAREASOLID(", ifc);
        Assert.Contains("=IFCFACETEDBREP(", ifc);
    }

    private static string ExportDirectColumn(GeometryData geometry, IfcProfile profile)
    {
        var info = new RevitFileInfo();
        info.Elements.Add(new Element
        {
            Id = 402,
            IsDiscovered = true,
            CategoryId = -2000100,
            Category = "OST_Columns",
            Name = "Direct tessellated column",
            References = [3],
            Parameters =
            [
                new Parameter { Id = -1012100, StorageType = StorageType.ElementId, Value = 3 },
            ],
            BoundingBox = geometry.BoundingBox,
            Geometry = geometry,
        });
        string path = Path.Combine(Path.GetTempPath(), $"revitreader-direct-column-{Guid.NewGuid():N}.ifc");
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
    public void ValidatedMappedCylinder_ExportsCircleSweptSolidInsideRepresentationMap()
    {
        const int symbolId = 201;
        GeometryData symbolGeometry = CircularPrism(includeAnalyticProvenance: true);
        GeometryData instanceGeometry = CircularPrism(includeAnalyticProvenance: true);
        instanceGeometry.ExactMappedInstances =
        [
            new GeoInstance
            {
                SymbolId = symbolId,
                Transform = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0],
            },
        ];
        var symbol = new Element
        {
            Id = symbolId,
            IsBlockOnly = true,
            Geometry = symbolGeometry,
        };
        var instance = new Element
        {
            Id = 202,
            TypeId = symbolId,
            IsDiscovered = true,
            CategoryId = -2000340,
            Category = "OST_GenericModel",
            Name = "Mapped analytic cylinder",
            References = [3],
            Parameters =
            [
                new Parameter
                {
                    Id = -1012100,
                    StorageType = StorageType.ElementId,
                    Value = 3,
                },
            ],
            BoundingBox = instanceGeometry.BoundingBox,
            Geometry = instanceGeometry,
        };
        var info = new RevitFileInfo();
        info.Elements.Add(symbol);
        info.Elements.Add(instance);
        string path = Path.Combine(Path.GetTempPath(),
            $"revitreader-mapped-cylinder-{Guid.NewGuid():N}.ifc");

        try
        {
            new IfcExporter().Export(info, path);
            string ifc = File.ReadAllText(path);

            Assert.Contains("=IFCBUILDINGELEMENTPROXY(", ifc);
            Assert.Single(Regex.Matches(ifc, "=IFCREPRESENTATIONMAP\\("));
            Assert.Single(Regex.Matches(ifc, "=IFCMAPPEDITEM\\("));
            Assert.Single(Regex.Matches(ifc, "=IFCCIRCLEPROFILEDEF\\("));
            Assert.Single(Regex.Matches(ifc, "=IFCEXTRUDEDAREASOLID\\("));
            Assert.Contains("'SweptSolid'", ifc);
            Assert.DoesNotContain("=IFCFACETEDBREP(", ifc);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    private static GeometryData CircularPrism(bool includeAnalyticProvenance)
    {
        const int segmentCount = 24;
        const double radius = 0.25;
        double[] origin = [0, 0, 0.5];
        double[] axis = [0, 1, 0];
        double[] referenceDirection = [1, 0, 0];
        double[] secondRadialDirection = [0, 0, -1];
        var lower = new List<double[]>(segmentCount);
        var upper = new List<double[]>(segmentCount);
        for (int index = 0; index < segmentCount; index++)
        {
            double angle = 2 * Math.PI * index / segmentCount;
            double radialX = radius * Math.Cos(angle);
            double radialY = radius * Math.Sin(angle);
            double[] radial =
            [
                radialX * referenceDirection[0] + radialY * secondRadialDirection[0],
                radialX * referenceDirection[1] + radialY * secondRadialDirection[1],
                radialX * referenceDirection[2] + radialY * secondRadialDirection[2],
            ];
            lower.Add([
                origin[0] + radial[0] - 2 * axis[0],
                origin[1] + radial[1] - 2 * axis[1],
                origin[2] + radial[2] - 2 * axis[2],
            ]);
            upper.Add([
                origin[0] + radial[0] + 2 * axis[0],
                origin[1] + radial[1] + 2 * axis[1],
                origin[2] + radial[2] + 2 * axis[2],
            ]);
        }

        var faces = new List<GeoFace>();
        for (int index = 0; index < segmentCount; index++)
        {
            int next = (index + 1) % segmentCount;
            var face = new GeoFace
            {
                OuterVertices =
                [lower[index], lower[next], upper[next], upper[index]],
            };
            if (includeAnalyticProvenance)
            {
                face.AnalyticCylinderOrigin = (double[])origin.Clone();
                face.AnalyticCylinderAxis = (double[])axis.Clone();
                face.AnalyticCylinderReferenceDirection =
                    (double[])referenceDirection.Clone();
                face.AnalyticCylinderRadius = radius;
            }
            faces.Add(face);
        }
        faces.Add(new GeoFace
        {
            OuterVertices = lower.AsEnumerable().Reverse().ToList(),
        });
        faces.Add(new GeoFace
        {
            OuterVertices = upper,
        });

        return new GeometryData
        {
            BoundingBox = [-radius, -2, 0.5 - radius, radius, 2, 0.5 + radius],
            Faces = faces,
            BrepSolids =
            [
                new GeoBrepSolid
                {
                    IsClosed = true,
                    FaceIndices = Enumerable.Range(0, faces.Count).ToList(),
                },
            ],
        };
    }

    private static (int CircleProfiles, int FacetedBreps) ExportMappedCounts(GeometryData symbolGeometry, IfcProfile profile = IfcProfile.Current)
    {
        const int symbolId = 301;
        GeometryData instanceGeometry = TriangulatedTwoSegmentCylinder(includeAnalyticProvenance: true);
        instanceGeometry.ExactMappedInstances =
        [
            new GeoInstance
            {
                SymbolId = symbolId,
                Transform = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0],
            },
        ];
        var info = new RevitFileInfo();
        info.Elements.Add(new Element { Id = symbolId, IsBlockOnly = true, Geometry = symbolGeometry });
        info.Elements.Add(new Element
        {
            Id = 302,
            TypeId = symbolId,
            IsDiscovered = true,
            CategoryId = -2000340,
            Category = "OST_GenericModel",
            Name = "Mapped tessellated cylinder",
            References = [3],
            Parameters =
            [
                new Parameter { Id = -1012100, StorageType = StorageType.ElementId, Value = 3 },
            ],
            BoundingBox = instanceGeometry.BoundingBox,
            Geometry = instanceGeometry,
        });
        string path = Path.Combine(Path.GetTempPath(),
            $"revitreader-mapped-tessellated-{Guid.NewGuid():N}.ifc");
        try
        {
            new IfcExporter { Profile = profile }.Export(info, path);
            string ifc = File.ReadAllText(path);
            Assert.Single(Regex.Matches(ifc, "=IFCMAPPEDITEM\\("));
            return (Regex.Matches(ifc, "=IFCCIRCLEPROFILEDEF\\(").Count,
                Regex.Matches(ifc, "=IFCFACETEDBREP\\(").Count);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    /// <summary>
    /// A 24-sided cylinder around the Y axis whose sides are stacked in two segments of triangles and whose caps are
    /// triangle fans; one cap also carries the alternative cycle of the same ring.
    /// </summary>
    private static GeometryData TriangulatedTwoSegmentCylinder(bool includeAnalyticProvenance)
    {
        const int segmentCount = 24;
        const double radius = 0.25;
        double[] origin = [0, 0, 0.5];
        double[] axis = [0, 1, 0];
        double[] referenceDirection = [1, 0, 0];
        double[] levels = [-2, 0, 2];
        var rings = levels.Select(level => Enumerable.Range(0, segmentCount).Select(index =>
        {
            double angle = 2 * Math.PI * index / segmentCount;
            return new[]
            {
                origin[0] + radius * Math.Cos(angle),
                origin[1] + level,
                origin[2] - radius * Math.Sin(angle),
            };
        }).ToList()).ToList();

        GeoFace Side(double[] a, double[] b, double[] c)
        {
            var face = new GeoFace { OuterVertices = [a, b, c] };
            if (includeAnalyticProvenance)
            {
                face.AnalyticCylinderOrigin = (double[])origin.Clone();
                face.AnalyticCylinderAxis = (double[])axis.Clone();
                face.AnalyticCylinderReferenceDirection = (double[])referenceDirection.Clone();
                face.AnalyticCylinderRadius = radius;
            }
            return face;
        }

        var faces = new List<GeoFace>();
        for (int stack = 0; stack < 2; stack++)
            for (int index = 0; index < segmentCount; index++)
            {
                int next = (index + 1) % segmentCount;
                var lower = rings[stack];
                var upper = rings[stack + 1];
                faces.Add(Side(lower[index], lower[next], upper[next]));
                faces.Add(Side(lower[index], upper[next], upper[index]));
            }
        foreach (var (ring, reversed) in new[] { (rings[0], true), (rings[2], false) })
            for (int index = 1; index < segmentCount - 1; index++)
            {
                var cap = new GeoFace
                {
                    OuterVertices = reversed
                        ? [ring[0], ring[index + 1], ring[index]]
                        : [ring[0], ring[index], ring[index + 1]],
                };
                if (index == 1) cap.AlternativeOuterVertices = cap.OuterVertices.AsEnumerable().Reverse().ToList();
                faces.Add(cap);
            }

        return new GeometryData
        {
            BoundingBox = [-radius, -2, 0.5 - radius, radius, 2, 0.5 + radius],
            Faces = faces,
            BrepSolids =
            [
                new GeoBrepSolid
                {
                    IsClosed = true,
                    FaceIndices = Enumerable.Range(0, faces.Count).ToList(),
                },
            ],
        };
    }
}
