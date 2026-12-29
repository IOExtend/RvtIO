using RvtIO.Ifc;
using RvtIO.Model;
using RvtIO.Parsing;
using System.Text.RegularExpressions;
using Xunit;

namespace RvtIO.Tests;

public class IfcExporterCircularSegmentTests
{
    private const int PipeCategory = -2008044;
    private const int FlexPipeCategory = -2008050;
    private const int FlexDuctCategory = -2008020;

    [Fact]
    public void StraightRoundPipeWithCylinderProvenance_ExportsCircleExtrusionWithANamedProfile()
    {
        string ifc = Export(Tube(0.25, hollowRadius: 0, provenance: true), PipeCategory, IfcProfile.Current);

        Assert.Contains("=IFCFLOWSEGMENT(", ifc);
        Assert.Single(Regex.Matches(ifc, "=IFCEXTRUDEDAREASOLID\\("));
        Assert.Single(Regex.Matches(ifc, "=IFCCIRCLEPROFILEDEF\\(\\.AREA\\.,'[^']+',#\\d+,76\\.2\\d*[,)]"));
        Assert.DoesNotContain("=IFCFACETEDBREP(", ifc);
    }

    [Fact]
    public void RoundPipeWithoutCylinderProvenance_StaysAFacetedBrep()
    {
        string ifc = Export(Tube(0.25, hollowRadius: 0, provenance: false), PipeCategory, IfcProfile.Current);

        Assert.Contains("=IFCFACETEDBREP(", ifc);
        Assert.DoesNotContain("=IFCCIRCLEPROFILEDEF(", ifc);
    }

    [Theory]
    [InlineData(FlexDuctCategory)]
    [InlineData(FlexPipeCategory)]
    public void FlexSegmentWithCylinderProvenance_StaysAFacetedBrep(int category)
    {
        string ifc = Export(Tube(0.25, hollowRadius: 0, provenance: true), category, IfcProfile.Current);

        Assert.Contains("=IFCFACETEDBREP(", ifc);
        Assert.DoesNotContain("=IFCCIRCLEPROFILEDEF(", ifc);
    }

    [Fact]
    public void BentRoundSegment_StaysAFacetedBrep()
    {
        GeometryData bent = Tube(0.25, hollowRadius: 0, provenance: true);
        // bend the far cap sideways: the faces still say cylinder, the body is no longer a straight extrusion
        foreach (var face in bent.Faces)
            foreach (var point in face.OuterVertices!.Where(point => point[1] > 0)) point[0] += 0.5;
        string ifc = Export(bent, PipeCategory, IfcProfile.Current);

        Assert.Contains("=IFCFACETEDBREP(", ifc);
        Assert.DoesNotContain("=IFCCIRCLEPROFILEDEF(", ifc);
    }

    [Fact]
    public void RoundPipe_InTheLegacyProfile_StaysAFacetedBrep()
    {
        string ifc = Export(Tube(0.25, hollowRadius: 0, provenance: true), PipeCategory, IfcProfile.Legacy);

        Assert.Contains("=IFCFACETEDBREP(", ifc);
        Assert.DoesNotContain("=IFCEXTRUDEDAREASOLID(", ifc);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HollowTubeWithTwoCoaxialCylinders_ExportsHollowCircleExtrusion(bool archiveFaces)
    {
        GeometryData tube = Tube(0.25, hollowRadius: 0.2, provenance: true);

        using var scratch = new MemoryStream();
        if (archiveFaces)
            new GeometryFaceStore(new PartitionChunks.Backing(scratch)).ArchiveForExport(new Element { Geometry = tube });
        var sourceFaces = tube.ReadFaces;

        Assert.True(IfcExporter.TryGetExactCircularExtrusion(tube, out var extrusion));
        Assert.Same(sourceFaces, tube.ReadFaces);
        Assert.Equal(0.25, extrusion.RadiusFt, 10);
        Assert.Equal(0.2, extrusion.InnerRadiusFt, 10);
        Assert.Equal(4, extrusion.LengthFt, 10);

        string ifc = Export(tube, PipeCategory, IfcProfile.Current);
        Assert.Single(Regex.Matches(ifc, "=IFCCIRCLEHOLLOWPROFILEDEF\\(\\.AREA\\.,'[^']+',#\\d+,76\\.2\\d*,15\\.24\\d*\\)"));
        Assert.DoesNotContain("=IFCFACETEDBREP(", ifc);
    }

    [Fact]
    public void FacesTakenOutOfTheArchive_GoBackToItBeforeTheFileIsWritten()
    {
        string Run(bool archiveAgain, out GeometryData tube)
        {
            tube = Tube(0.25, hollowRadius: 0, provenance: false);
            using var scratch = new MemoryStream();
            var store = new GeometryFaceStore(new PartitionChunks.Backing(scratch));
            store.ArchiveForExport(new Element { Geometry = tube });
            Assert.IsNotType<List<GeoFace>>(tube.ReadFaces);
            // A read of the whole list, as most products of a model have by the end of the product loop, takes it out of the archive.
            Assert.IsType<List<GeoFace>>(tube.Faces);
            return Export(tube, PipeCategory, IfcProfile.Current, archiveAgain ? store.ArchiveForExport : null);
        }

        string held = Run(archiveAgain: false, out var heldTube);
        Assert.IsType<List<GeoFace>>(heldTube.ReadFaces);

        string archived = Run(archiveAgain: true, out var archivedTube);
        Assert.IsNotType<List<GeoFace>>(archivedTube.ReadFaces);
        Assert.Equal(heldTube.Faces.Count, archivedTube.ReadFaces.Count);
        Assert.Contains("=IFCFACETEDBREP(", archived);
        Assert.Equal(Regex.Replace(held, "^FILE_NAME.*$", "", RegexOptions.Multiline),
            Regex.Replace(archived, "^FILE_NAME.*$", "", RegexOptions.Multiline));
    }

    [Fact]
    public void HollowTube_WithoutProvenanceOrInTheLegacyProfile_StaysAFacetedBrep()
    {
        Assert.False(IfcExporter.TryGetExactCircularExtrusion(Tube(0.25, 0.2, provenance: false), out _));
        string legacy = Export(Tube(0.25, 0.2, provenance: true), PipeCategory, IfcProfile.Legacy);
        Assert.DoesNotContain("=IFCCIRCLEHOLLOWPROFILEDEF(", legacy);
        Assert.Contains("=IFCFACETEDBREP(", legacy);
    }

    [Fact]
    public void HollowTubeWhoseInnerCylinderRunsTheOtherWay_StillRecoversTheTube()
    {
        GeometryData tube = Tube(0.25, hollowRadius: 0.2, provenance: true);
        foreach (var face in tube.Faces.Where(face => Math.Abs(face.AnalyticCylinderRadius - 0.2) < 1e-9))
            face.AnalyticCylinderAxis = [0, -1, 0];

        Assert.True(IfcExporter.TryGetExactCircularExtrusion(tube, out var extrusion));
        Assert.Equal(0.2, extrusion.InnerRadiusFt, 10);
    }

    [Fact]
    public void HollowTubeWhoseInnerCylinderIsOffAxis_StaysAFacetedBrep()
    {
        GeometryData tube = Tube(0.25, hollowRadius: 0.2, provenance: true);
        foreach (var face in tube.Faces.Where(face => Math.Abs(face.AnalyticCylinderRadius - 0.2) < 1e-9))
            face.AnalyticCylinderOrigin![0] += 0.01;

        Assert.False(IfcExporter.TryGetExactCircularExtrusion(tube, out _));
    }

    [Fact]
    public void SeamSliverBetweenTwoCylinderHalves_StillRecoversTheCircle()
    {
        GeometryData split = SplitCylinder(withSliverFaces: false);

        Assert.True(IfcExporter.TryGetExactCircularExtrusion(split, out var extrusion));
        Assert.Equal(0.5, extrusion.RadiusFt, 10);
        Assert.Equal(3, extrusion.LengthFt, 10);
    }

    [Fact]
    public void MissingSideFaceWiderThanASliver_StaysAFacetedBrep()
    {
        GeometryData gapped = SplitCylinder(withSliverFaces: false, widerGap: true);

        Assert.False(IfcExporter.TryGetExactCircularExtrusion(gapped, out _));
    }


    private const int ConduitCategory = -2008132;
    private const int DuctCategory = -2008000;
    private const int FoundationCategory = -2001300;

    [Theory]
    [InlineData(FoundationCategory, "=IFCSLAB(")]
    [InlineData(DuctCategory, "=IFCFLOWSEGMENT(")]
    [InlineData(ConduitCategory, "=IFCFLOWSEGMENT(")]
    public void RoundFoundationSlabDuctAndConduitWithCylinderProvenance_ExportCircleExtrusions(int category, string product)
    {
        string ifc = Export(Tube(0.25, hollowRadius: 0, provenance: true), category, IfcProfile.Current);

        Assert.Contains(product, ifc);
        Assert.Single(Regex.Matches(ifc, "=IFCEXTRUDEDAREASOLID\\("));
        Assert.Single(Regex.Matches(ifc, "=IFCCIRCLEPROFILEDEF\\(\\.AREA\\.,'[^']+',"));
        Assert.DoesNotContain("=IFCFACETEDBREP(", ifc);
    }

    [Fact]
    public void CircleProfile_IsNamedAfterTheTypeOfTheProduct_WithoutTheFamilyPart()
    {
        string ifc = Export(Tube(0.25, hollowRadius: 0, provenance: true), PipeCategory, IfcProfile.Current);

        // the family part ("OST_PipeCurves") is left off, as Revit names the profile after the type alone
        Assert.Equal("'Pipe Types:Test Type:502'", Regex.Match(ifc, @"=IFCCIRCLEPROFILEDEF\(\.AREA\.,('[^']*'),").Groups[1].Value);
    }

    [Fact]
    public void HollowTubeInAMappedSymbol_ExportsHollowCircleExtrusionInTheRepresentationMap()
    {
        string ifc = ExportMapped(Tube(0.25, hollowRadius: 0.2, provenance: true), PipeCategory, IfcProfile.Current, symbolClipped: false, out _);

        Assert.Single(Regex.Matches(ifc, "=IFCREPRESENTATIONMAP\\("));
        Assert.Single(Regex.Matches(ifc, "=IFCMAPPEDITEM\\("));
        Assert.Single(Regex.Matches(ifc, "=IFCCIRCLEHOLLOWPROFILEDEF\\(\\.AREA\\.,'[^']+',#\\d+,76\\.2\\d*,15\\.24\\d*\\)"));
        Assert.DoesNotContain("=IFCFACETEDBREP(", ifc);
    }

    [Fact]
    public void CylinderWithOnePointHalfAPercentOffTheCircle_StaysAFacetedBrep()
    {
        GeometryData tube = Tube(0.25, hollowRadius: 0, provenance: true);
        MovePointRadially(tube, tube.Faces[0].OuterVertices![0], axisIndex: 1, factor: 0.995);

        Assert.False(IfcExporter.TryGetExactCircularExtrusion(tube, out _));
    }

    [Fact]
    public void SeamSliverCylinder_WithAPointOffTheCircleAwayFromTheSeam_StaysAFacetedBrep()
    {
        // the pristine split cylinder with its sliver faces present is recovered; a middle ring point 0.5% off the circle is not
        GeometryData whole = SplitCylinder(withSliverFaces: true, seamScale: 1);
        GeometryData split = SplitCylinder(withSliverFaces: true, seamScale: 1);
        MovePointRadially(split, split.Faces[2].OuterVertices![0], axisIndex: 2, factor: 0.995);

        Assert.True(IfcExporter.TryGetExactCircularExtrusion(whole, out _));
        Assert.False(IfcExporter.TryGetExactCircularExtrusion(split, out _));
        // and the same off-circle point on a cylinder whose seam strip is missing
        GeometryData gapped = SplitCylinder(withSliverFaces: false);
        MovePointRadially(gapped, gapped.Faces[2].OuterVertices![0], axisIndex: 2, factor: 0.995);
        Assert.False(IfcExporter.TryGetExactCircularExtrusion(gapped, out _));
    }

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
    public void MappedInstance_WhoseOwnPlacedSymbolsWereClipped_KeepsItsLegacyGrade()
    {
        // the legacy profile never wrote the body from the mapped symbols' full geometry: the cut of the instance still counts
        ExportMapped(Tube(0.25, 0, provenance: true), PipeCategory, IfcProfile.Legacy, symbolClipped: false, out var plain, instanceClipped: true);
        ExportMapped(Tube(0.25, 0, provenance: true), PipeCategory, IfcProfile.Legacy, symbolClipped: false, out var unclipped, instanceClipped: false);

        Assert.Equal(GeometryQualityClass.Approximated, Assert.Single(plain).Quality);
        Assert.Equal(GeometryQualityClass.Exact, Assert.Single(unclipped).Quality);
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

    /// <summary>Moves every vertex equal to <paramref name="point"/> (the faces share the corner by value) towards the axis of
    /// the cylinder (the Y axis of the tube, the Z axis of the split cylinder) by <paramref name="factor"/>; <paramref name="axisIndex"/> is the axis coordinate left as it is.</summary>
    private static void MovePointRadially(GeometryData geometry, double[] point, int axisIndex, double factor)
    {
        double[] target = (double[])point.Clone();
        foreach (var vertex in geometry.Faces.SelectMany(face => face.OuterVertices!.Concat(face.InnerVertices?.SelectMany(loop => loop) ?? [])))
            if (vertex[0] == target[0] && vertex[1] == target[1] && vertex[2] == target[2])
                for (int index = 0; index < 3; index++)
                    if (index != axisIndex) vertex[index] *= factor;
    }

    private static string Export(GeometryData geometry, int category, IfcProfile profile, Action<Element>? archive = null)
    {
        var info = new RevitFileInfo { ExportGeometryArchive = archive };
        info.Elements.Add(new Element
        {
            Id = 502,
            IsDiscovered = true,
            CategoryId = category,
            Category = "OST_PipeCurves",
            Name = "Pipe Types:Test Type:502",
            References = [3],
            Parameters =
            [
                new Parameter { Id = -1012100, StorageType = StorageType.ElementId, Value = 3 },
            ],
            BoundingBox = geometry.BoundingBox,
            Geometry = geometry,
        });
        string path = Path.Combine(Path.GetTempPath(), $"revitreader-segment-{Guid.NewGuid():N}.ifc");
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

    /// <summary>
    /// A cylinder of radius one half and length three around the Z axis, 14 ring points: two seam gaps between the 12 side
    /// quads, narrow ones (a sliver) or, with <paramref name="widerGap"/>, as wide as the quads themselves.
    /// </summary>
    private static GeometryData SplitCylinder(bool withSliverFaces, bool widerGap = false, double seamScale = 0.9995)
    {
        const double radius = 0.5;
        double[] origin = [0, 0, 0], axis = [0, 0, 1], reference = [1, 0, 0];
        // angles of the ring points: two runs of 6 quads, the seams at the top and the bottom of the circle
        double halfGap = widerGap ? Math.PI / 12 : Math.PI / 180;
        var angles = new List<double>();
        for (int run = 0; run < 2; run++)
        {
            double start = run * Math.PI + halfGap, end = (run + 1) * Math.PI - halfGap;
            for (int index = 0; index <= 6; index++) angles.Add(start + (end - start) * index / 6);
        }
        List<double[]> Ring(double z) => angles.Select(angle =>
        {
            // the seam ends sit slightly inside the circle, as the decoded strip's ends do
            bool seam = angle == angles[0] || angle == angles[6] || angle == angles[7] || angle == angles[13];
            double r = seam && !widerGap ? radius * seamScale : radius;
            return new[] { r * Math.Cos(angle), r * Math.Sin(angle), z };
        }).ToList();
        var low = Ring(0);
        var high = Ring(3);

        var faces = new List<GeoFace>();
        for (int index = 0; index < angles.Count; index++)
        {
            int next = (index + 1) % angles.Count;
            if (index is 6 or 13)
            {
                if (!withSliverFaces) continue;
            }
            faces.Add(new GeoFace
            {
                OuterVertices = [low[index], low[next], high[next], high[index]],
                AnalyticCylinderOrigin = (double[])origin.Clone(),
                AnalyticCylinderAxis = (double[])axis.Clone(),
                AnalyticCylinderReferenceDirection = (double[])reference.Clone(),
                AnalyticCylinderRadius = radius,
            });
        }
        faces.Add(new GeoFace { OuterVertices = low.AsEnumerable().Reverse().ToList() });
        faces.Add(new GeoFace { OuterVertices = high });
        return new GeometryData
        {
            BoundingBox = [-radius, -radius, 0, radius, radius, 3],
            Faces = faces,
            BrepSolids = [new GeoBrepSolid { IsClosed = true, FaceIndices = Enumerable.Range(0, faces.Count).ToList() }],
        };
    }
}
