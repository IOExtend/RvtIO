using RvtIO.Ifc;
using RvtIO.Model;
using System.Text.RegularExpressions;
using Xunit;

namespace RvtIO.Tests;

public class IfcExporterCircularSegmentTests
{
    private const int PipeCategory = -2008044;
    private const int FlexPipeCategory = -2008050;
    private const int FlexDuctCategory = -2008020;

    [Fact]
    public void MappedInstance_WhoseOwnPlacedSymbolsWereClipped_GradesExactWhenItsBodyIsTheMappedSymbol()
    {
        ExportMapped(Tube(0.25, 0, provenance: true), PipeCategory, IfcProfile.Current, symbolClipped: false, out var plain, instanceClipped: true);
        ExportMapped(Tube(0.25, 0, provenance: true), PipeCategory, IfcProfile.Current, symbolClipped: true, out var clippedSymbol, instanceClipped: true);

        Assert.Equal(GeometryQualityClass.Exact, Assert.Single(plain).Quality);
        // the symbol's own cut still counts
        Assert.Equal(GeometryQualityClass.Approximated, Assert.Single(clippedSymbol).Quality);
    }

    [Fact]
    public void DirectInstance_WhoseBodyWasClipped_StillGradesApproximated()
    {
        GeometryData clipped = Tube(0.25, 0, provenance: true);
        clipped.PlacedSymbolClipped = true;
        var exporter = ExportDirect(clipped, PipeCategory);

        Assert.Equal(GeometryQualityClass.Approximated, Assert.Single(exporter.ExportedElementQualities).Quality);
    }

    private static IfcExporter ExportDirect(GeometryData geometry, int category)
    {
        var info = new RevitFileInfo();
        info.Elements.Add(new Element
        {
            Id = 502, IsDiscovered = true, CategoryId = category, Category = "OST_PipeCurves", Name = "Pipe Types:Test Type:502",
            References = [3],
            Parameters = [new Parameter { Id = -1012100, StorageType = StorageType.ElementId, Value = 3 }],
            BoundingBox = geometry.BoundingBox, Geometry = geometry,
        });
        string path = Path.Combine(Path.GetTempPath(), $"revitreader-segment-{Guid.NewGuid():N}.ifc");
        var exporter = new IfcExporter { Profile = IfcProfile.Current };
        try { exporter.Export(info, path); }
        finally { if (File.Exists(path)) File.Delete(path); }
        return exporter;
    }

    private static string ExportMapped(GeometryData symbolGeometry, int category, IfcProfile profile, bool symbolClipped,
        out IReadOnlyList<ElementGeometryQuality> qualities, bool instanceClipped = false)
    {
        const int symbolId = 601;
        symbolGeometry.PlacedSymbolClipped = symbolClipped;
        var instanceGeometry = new GeometryData
        {
            BoundingBox = symbolGeometry.BoundingBox,
            Faces = symbolGeometry.Faces,
            BrepSolids = symbolGeometry.BrepSolids,
            PlacedSymbolClipped = instanceClipped,
            ExactMappedInstances = [new GeoInstance { SymbolId = symbolId, Transform = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0] }],
        };
        var info = new RevitFileInfo();
        info.Elements.Add(new Element { Id = symbolId, IsBlockOnly = true, Geometry = symbolGeometry });
        info.Elements.Add(new Element
        {
            Id = 602, TypeId = symbolId, IsDiscovered = true, CategoryId = category, Category = "OST_PipeCurves",
            Name = "Pipe Types:Test Type:602", References = [3],
            Parameters = [new Parameter { Id = -1012100, StorageType = StorageType.ElementId, Value = 3 }],
            BoundingBox = instanceGeometry.BoundingBox, Geometry = instanceGeometry,
        });
        string path = Path.Combine(Path.GetTempPath(), $"revitreader-segment-mapped-{Guid.NewGuid():N}.ifc");
        var exporter = new IfcExporter { Profile = profile };
        try
        {
            exporter.Export(info, path);
            qualities = exporter.ExportedElementQualities.Where(quality => quality.Id == 602).ToList();
            return File.ReadAllText(path);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    /// <summary>A 12-sided tube around the Y axis, four feet long: one cylinder, or two coaxial ones with annular caps.</summary>
    private static GeometryData Tube(double radius, double hollowRadius, bool provenance)
    {
        const int segments = 12;
        double[] origin = [0, 0, 0];
        double[] axis = [0, 1, 0];
        double[] reference = [1, 0, 0];
        List<double[]> Ring(double r, double y) => Enumerable.Range(0, segments).Select(index =>
        {
            double angle = 2 * Math.PI * index / segments;
            return new[] { r * Math.Cos(angle), y, -r * Math.Sin(angle) };
        }).ToList();

        var faces = new List<GeoFace>();
        void AddSides(double r)
        {
            var low = Ring(r, -2);
            var high = Ring(r, 2);
            for (int index = 0; index < segments; index++)
            {
                int next = (index + 1) % segments;
                var face = new GeoFace { OuterVertices = [low[index], low[next], high[next], high[index]] };
                if (provenance)
                {
                    face.AnalyticCylinderOrigin = (double[])origin.Clone();
                    face.AnalyticCylinderAxis = (double[])axis.Clone();
                    face.AnalyticCylinderReferenceDirection = (double[])reference.Clone();
                    face.AnalyticCylinderRadius = r;
                }
                faces.Add(face);
            }
        }
        AddSides(radius);
        if (hollowRadius > 0) AddSides(hollowRadius);
        foreach (double y in new[] { -2.0, 2.0 })
            faces.Add(new GeoFace
            {
                OuterVertices = Ring(radius, y),
                InnerVertices = hollowRadius > 0 ? [Ring(hollowRadius, y)] : null,
            });

        return new GeometryData
        {
            BoundingBox = [-radius, -2, -radius, radius, 2, radius],
            Faces = faces,
            BrepSolids = [new GeoBrepSolid { IsClosed = true, FaceIndices = Enumerable.Range(0, faces.Count).ToList() }],
        };
    }

}
