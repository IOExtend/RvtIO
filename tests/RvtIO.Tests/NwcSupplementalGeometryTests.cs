using IOScene;
using RvtIO.BuiltIns;
using RvtIO.Meshes;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Scene;
using Xunit;

namespace RvtIO.Tests;

public class NwcSupplementalGeometryTests
{
    [Fact]
    public void NativeSceneIncludesModelLineAndReinforcementButSkipsDetailAndSketchCurves()
    {
        var modelLine = Line(1, BuiltInCategory.OST_MEPSpaceSeparationLines, detail: false);
        var detail = Line(2, BuiltInCategory.OST_Lines, detail: true);
        var sketch = Line(3, BuiltInCategory.OST_SketchLines, detail: false);
        var bar = RebarReaderTests.Bar(4, systemId: 0);
        var document = RvtDocument.FromInfo(new RevitFileInfo { Elements = [modelLine, detail, sketch, bar] });

        Assert.Empty(RvtSceneReader.Read(document, new() { ModelKey = "model" }).Document.Elements);
        var scene = RvtSceneReader.Read(document, new() { ModelKey = "model", IncludeModelLinesAndReinforcement = true });

        Assert.Equal(new long[] { 1, 4 }, scene.Document.Elements.Select(item => item.Id));
        Assert.Equal(2, scene.ElementsWithGeometry);
        var linePlacement = Assert.Single(scene.Document.Instances, item => item.ElementId == 1);
        var geometry = Assert.Single(scene.Document.Geometries, item => item.Id == linePlacement.GeometryId);
        Assert.Equal(SceneTopology.Lines, geometry.Topology);
        var translation = linePlacement.Transform!.Value.Translation;
        Assert.Equal(0.3048, translation.X, 12);
        Assert.Equal(0.6096, translation.Y, 12);
        Assert.Equal(0.9144, translation.Z, 12);
        Assert.Collection(geometry.Vertices, point => Assert.Equal(Vector3d.Zero, point), point => Assert.Equal(0.6096, point.X, 12));
        var native = Nwc.NwcExport.Build(scene.Document, "model.rvt", 0, DateTime.UnixEpoch, native: true);
        Assert.Equal(new[] { 0, 1 }, Assert.Single(native.Meshes, m => m.LineIndices.Count > 0).LineIndices);
        Assert.NotEmpty(Assert.Single(native.Meshes, m => m.TriangleCount > 0).Indices);
    }

    [Fact]
    public void ReinforcementMeshesComeWithoutAnyLines()
    {
        var (area, host) = AreaReinforcement();
        var bar = RebarReaderTests.Bar(4, systemId: 0);
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [Line(3, BuiltInCategory.OST_Lines, detail: false), area, host, bar],
        });
        var all = RvtSceneReader.Read(document, new() { ModelKey = "model", IncludeModelLinesAndReinforcement = true }).Document;
        Assert.Equal(new long[] { 1, 3, 4 }, all.Elements.Select(item => item.Id).Order());

        var scene = RvtSceneReader.Read(document, new() { ModelKey = "model", IncludeReinforcementMeshes = true }).Document;

        // the area reinforcement is listed, without its outline
        Assert.Equal(new long[] { area.Id, bar.Id }, scene.Elements.Select(item => item.Id).Order());
        Assert.DoesNotContain(scene.Instances, item => item.ElementId == area.Id);
        var geometry = Assert.Single(scene.Geometries);
        Assert.Equal(SceneTopology.Triangles, geometry.Topology);
        var same = Assert.Single(all.Geometries, item => item.Topology == SceneTopology.Triangles);
        Assert.Equal(same.Vertices, geometry.Vertices);
        Assert.Equal(same.Indices, geometry.Indices);
        Assert.Equal(all.Instances.Single(item => item.ElementId == bar.Id).Transform, Assert.Single(scene.Instances).Transform);
    }

    // The element of a bar and that of its type can have the name of a hook, a string found near their ids, and the bar no type parameter.
    [Fact]
    public void ABarHasTheNameAndTheTypeOfItsStoredBarType()
    {
        var bar = RebarReaderTests.Bar(4, systemId: 0);
        bar.Name = "Hook 90";
        var type = new Element { Id = bar.TypeId, Name = "Hook 90" };
        type.Parameters.Add(new Parameter { Id = (int)BuiltInParameter.ALL_MODEL_TYPE_MARK, StorageType = StorageType.String, Value = "T8" });
        var document = RvtDocument.FromInfo(new RevitFileInfo { Elements = [bar, type] });
        Assert.Null(document.GetTypeElement(bar));

        var scene = RvtSceneReader.Read(document, new() { ModelKey = "model", IncludeReinforcementMeshes = true }).Document;

        var element = Assert.Single(scene.Elements);
        Assert.Equal("Rebar 8", element.Name);
        Assert.Equal("Rebar 8", element.TypeName);
        var typeSet = Assert.Single(scene.PropertySets, set => set.Name == "Type" && element.PropertySetIds.Contains(set.Id));
        Assert.Contains(typeSet.Properties, property => property.Value.Text == "T8");
    }

    // A bar without a captured name takes the name and the properties of the bar type it stores, not its occurrence name.
    [Fact]
    public void ABarWithoutACapturedNameTakesTheNameOfItsStoredType()
    {
        var bar = RebarReaderTests.Bar(4, systemId: 0);
        bar.Name = "Hook 90";
        bar.RebarBars = bar.RebarBars! with { BarTypeName = null };
        var type = new Element { Id = bar.RebarBars.BarTypeId, Name = "Rebar 8" };
        type.Parameters.Add(new Parameter { Id = (int)BuiltInParameter.ALL_MODEL_TYPE_MARK, StorageType = StorageType.String, Value = "T8" });
        var document = RvtDocument.FromInfo(new RevitFileInfo { Elements = [bar, type] });

        var scene = RvtSceneReader.Read(document, new() { ModelKey = "model", IncludeReinforcementMeshes = true }).Document;

        var element = Assert.Single(scene.Elements);
        Assert.Equal("Rebar 8", element.Name);
        Assert.Equal("Rebar 8", element.TypeName);
        var typeSet = Assert.Single(scene.PropertySets, set => set.Name == "Type" && element.PropertySetIds.Contains(set.Id));
        Assert.Contains(typeSet.Properties, property => property.Value.Text == "T8");
    }

    // A bar whose stored type is missing keeps its captured name, and takes no properties from another type.
    [Fact]
    public void ABarWithAMissingStoredTypeTakesNoPropertiesOfAnotherType()
    {
        var bar = RebarReaderTests.Bar(4, systemId: 0);
        bar.Name = "Hook 90";
        bar.RebarBars = bar.RebarBars! with { BarTypeId = 901 };
        var hook = new Element { Id = bar.TypeId, Name = "Hook 90" };
        hook.Parameters.Add(new Parameter { Id = (int)BuiltInParameter.ALL_MODEL_TYPE_MARK, StorageType = StorageType.String, Value = "T8" });
        var document = RvtDocument.FromInfo(new RevitFileInfo { Elements = [bar, hook] });

        var scene = RvtSceneReader.Read(document, new() { ModelKey = "model", IncludeReinforcementMeshes = true }).Document;

        var element = Assert.Single(scene.Elements);
        Assert.Equal("Rebar 8", element.Name);
        Assert.Equal("Rebar 8", element.TypeName);
        Assert.DoesNotContain(scene.PropertySets, set => set.Name == "Type" && element.PropertySetIds.Contains(set.Id));
    }

    // A body that gives no triangle leaves a bar to its centre lines when only the triangle meshes are asked for. The legacy
    // option keeps what the body gives, also where both are set.
    [Theory]
    [InlineData("bounds only", 1, 0)]
    [InlineData("outline only", 1, 1)]
    [InlineData("face of no area", 1, 0)]
    [InlineData("sliver of rounded corners", 1, 1)]
    [InlineData("computed outline", 1, 1)]
    public void ABarWithoutASurfaceIsDrawnFromItsCentreLines(string body, int legacyElements, int legacyGeometries)
    {
        var plain = RvtDocument.FromInfo(new RevitFileInfo { Elements = [RebarReaderTests.Bar(4, systemId: 0)] });
        var expected = Assert.Single(RvtSceneReader.Read(plain, new() { ModelKey = "model", IncludeReinforcementMeshes = true })
            .Document.Geometries);

        static GeometryData Face(uint flags, double[] second, double[] third) => new()
        {
            Faces = [new() { OuterVertices = [[0, 0, 0], second, third], Normal = [0, 0, 1], GeometryNode = 1, GInfoFlags = flags }],
        };
        const uint Outline = ProductRules.FaceActiveFlag, Filled = Outline | ProductRules.FaceFillFlag;
        var bar = RebarReaderTests.Bar(4, systemId: 0);
        bar.Geometry = body switch
        {
            "outline only" => Face(Outline, [1, 0, 0], [1, 1, 0]),
            "face of no area" => Face(Filled, [1, 0, 0], [2, 0, 0]),
            "sliver of rounded corners" => Face(Filled, [0.1, 0.7, 0.3], [0.3, 2.1, 0.9]),
            _ => new(),
        };
        if (body == "computed outline") bar.SerializedComputedSymbolGeometry = Face(Outline, [1, 0, 0], [1, 1, 0]);
        var document = RvtDocument.FromInfo(new RevitFileInfo { Elements = [bar] });

        var scene = RvtSceneReader.Read(document, new() { ModelKey = "model", IncludeReinforcementMeshes = true }).Document;

        Assert.Equal(bar.Id, Assert.Single(scene.Elements).Id);
        var geometry = Assert.Single(scene.Geometries);
        Assert.Equal(SceneTopology.Triangles, geometry.Topology);
        Assert.Equal(expected.Vertices, geometry.Vertices);
        Assert.Equal(expected.Indices, geometry.Indices);
        var mesh = Assert.Single(ElementMeshes.Extract(document, new() { IncludeReinforcementMeshes = true }).Elements);
        Assert.Equal(MeshCoverage.Complete, mesh.Coverage);

        var legacy = RvtSceneReader.Read(document,
            new() { ModelKey = "model", IncludeReinforcementMeshes = true, IncludeModelLinesAndReinforcement = true }).Document;

        Assert.Equal(legacyElements, legacy.Elements.Count);
        Assert.Equal(legacyGeometries, legacy.Geometries.Count);
        if (body == "outline only")
            // the bar is drawn from its path alone, as in the plain scene: its unfilled body adds no triangles
            Assert.Equal(expected.Vertices, Assert.Single(legacy.Geometries).Vertices);
        else Assert.All(legacy.Geometries, item => Assert.NotEqual(expected.Vertices, item.Vertices));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ABarSharesOnlySymbolsWithUsableArea(bool usableArea)
    {
        var bar = RebarReaderTests.Bar(4, systemId: 0);
        var plain = RvtDocument.FromInfo(new RevitFileInfo { Elements = [bar] });
        var expected = Assert.Single(Assert.Single(ElementMeshes.Extract(plain, new() { IncludeReinforcementMeshes = true }).Elements).Meshes);
        var face = new GeoFace
        {
            OuterVertices = usableArea ? [[0, 0, 0], [1, 0, 0], [0, 1, 0]] : [[0, 0, 0], [0.1, 0.7, 0.3], [0.3, 2.1, 0.9]],
            Normal = [0, 0, 1], GeometryNode = 1, GInfoFlags = ProductRules.FaceActiveFlag | ProductRules.FaceFillFlag,
        };
        var symbol = new Element { Id = 800, Geometry = new() { Faces = [face] } };
        bar.Geometry = new()
        {
            Faces = [face],
            ExactMappedInstances = [new() { SymbolId = symbol.Id, Transform = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0] }],
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo { Elements = [bar, symbol] });

        var shared = ElementMeshes.Extract(document, new() { IncludeReinforcementMeshes = true });
        var mesh = Assert.Single(shared.Elements);
        Assert.Equal(MeshCoverage.Complete, mesh.Coverage);
        if (usableArea)
        {
            Assert.Equal(symbol.Id, Assert.Single(mesh.Placements).SymbolId);
            Assert.Empty(mesh.Meshes);
            Assert.Equal(3, Assert.Single(shared.Symbols[symbol.Id]).Indices.Length);
        }
        else
        {
            Assert.Empty(mesh.Placements);
            Assert.Empty(shared.Symbols);
            var tube = Assert.Single(mesh.Meshes);
            Assert.Equal(expected.Positions, tube.Positions);
            Assert.Equal(expected.Indices, tube.Indices);
        }

        var legacy = ElementMeshes.Extract(document, new() { IncludeModelLinesAndReinforcement = true, IncludeReinforcementMeshes = true });
        Assert.Equal(symbol.Id, Assert.Single(Assert.Single(legacy.Elements).Placements).SymbolId);
        Assert.Equal(3, Assert.Single(legacy.Symbols[symbol.Id]).Indices.Length);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void UnfilledFacesDoNotDrawOrReplaceTheBarPath(bool usableArea, bool mapped)
    {
        var bar = RebarReaderTests.Bar(4, systemId: 0);
        var plain = RvtDocument.FromInfo(new RevitFileInfo { Elements = [bar] });
        RvtSceneOptions options = new() { ModelKey = "model", IncludeReinforcementMeshes = true };
        var expected = Assert.Single(RvtSceneReader.Read(plain, options).Document.Geometries);
        var filled = new GeoFace
        {
            OuterVertices = usableArea ? [[0, 0, 0], [1, 0, 0], [0, 1, 0]] : [[0, 0, 0], [1, 0, 0], [2, 0, 0]],
            Normal = [0, 0, 1], GeometryNode = 1, GInfoFlags = ProductRules.FaceActiveFlag | ProductRules.FaceFillFlag,
        };
        var outline = new GeoFace
        {
            OuterVertices = [[10, 0, 0], [11, 0, 0], [10, 1, 0]],
            Normal = [0, 0, 1], GeometryNode = 2, GInfoFlags = ProductRules.FaceActiveFlag,
        };
        var symbol = new Element { Id = 800, Geometry = new() { Faces = [filled, outline] } };
        double[] identity = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0];
        using var scratch = new MemoryStream();
        if (mapped)
        {
            bar.Geometry = Assert.IsType<GeometryData>(ElementBuilder.TransformGeometry(symbol.Geometry, identity));
            bar.Geometry.ExactMappedInstances = [new() { SymbolId = symbol.Id, Transform = identity }];
            new GeometryFaceStore(new PartitionChunks.Backing(scratch), true).Archive(bar);
        }
        else bar.Geometry = new() { Faces = [filled, outline] };
        var document = RvtDocument.FromInfo(new RevitFileInfo { Elements = [bar, symbol] });

        var current = RvtSceneReader.Read(document, options).Document;
        Assert.Equal(bar.Id, Assert.Single(current.Elements).Id);
        var geometry = Assert.Single(current.Geometries);
        Assert.Equal(SceneTopology.Triangles, geometry.Topology);
        if (usableArea)
        {
            Assert.Equal(3, geometry.Indices.Count);
            Assert.All(geometry.Vertices, point => Assert.InRange(point.X, 0, 0.3048));
        }
        else
        {
            Assert.Equal(expected.Indices, geometry.Indices);
            Assert.Equal(expected.Vertices, geometry.Vertices);
        }

        var legacy = RvtSceneReader.Read(document, new()
        {
            ModelKey = "model", IncludeReinforcementMeshes = true, IncludeModelLinesAndReinforcement = true,
        }).Document;
        var original = Assert.Single(legacy.Geometries);
        Assert.Equal(usableArea ? 6 : 3, original.Indices.Count);
        var transform = Assert.Single(legacy.Instances).Transform!.Value;
        Assert.Contains(original.Vertices, point => transform.Apply(point).X >= 3.048);
    }

    // A body with a drawn face keeps that face when only the triangle meshes are asked for.
    [Fact]
    public void ABarWithADrawnFaceKeepsItsBody()
    {
        var plain = RvtDocument.FromInfo(new RevitFileInfo { Elements = [RebarReaderTests.Bar(4, systemId: 0)] });
        var centre = Assert.Single(RvtSceneReader.Read(plain, new() { ModelKey = "model", IncludeReinforcementMeshes = true })
            .Document.Geometries);

        var bar = RebarReaderTests.Bar(4, systemId: 0);
        bar.Geometry = new()
        {
            Faces = [new() { OuterVertices = [[0, 0, 0], [1, 0, 0], [1, 1, 0]], Normal = [0, 0, 1], GeometryNode = 1 }],
        };
        var scene = RvtSceneReader.Read(RvtDocument.FromInfo(new RevitFileInfo { Elements = [bar] }),
            new() { ModelKey = "model", IncludeReinforcementMeshes = true }).Document;

        var geometry = Assert.Single(scene.Geometries);
        Assert.NotEqual(centre.Vertices, geometry.Vertices);
    }

    [Fact]
    public void NativeExportKeepsTheStairIdAboveItsAlreadyDrawnComponents()
    {
        var triangle = new GeoFace
        {
            OuterVertices = [[0, 0, 0], [1, 0, 0], [1, 1, 0]],
            Normal = [0, 0, 1],
            GeometryNode = 1,
        };
        var run = Product(1, BuiltInCategory.OST_StairsRuns, "StairsRun", new() { Faces = [triangle] });
        var stair = Product(2, BuiltInCategory.OST_Stairs, "StairsElement", new()
        {
            Faces = [triangle],
            ExactMappedInstances = [new() { SymbolId = run.Id, Transform = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0] }],
        });
        stair.SerializedStairCore = [new(run.Id, 3708)];
        var document = RvtDocument.FromInfo(new RevitFileInfo { Elements = [run, stair] });

        // Both scene modes group the verified parts under the stair.
        var plain = RvtSceneReader.Read(document, new() { ModelKey = "model" }).Document;
        Assert.Equal(stair.Id, plain.Elements.Single(e => e.Id == run.Id).ParentId);
        Assert.Single(plain.Instances);
        var scene = RvtSceneReader.Read(document, new() { ModelKey = "model", IncludeModelLinesAndReinforcement = true }).Document;
        Assert.Equal(stair.Id, scene.Elements.Single(e => e.Id == run.Id).ParentId);
        Assert.Single(scene.Instances);
        var native = Nwc.NwcExport.Build(scene, "model.rvt", 0, DateTime.UnixEpoch, native: true);
        var parent = Assert.Single(native.RootNode!.Children);
        var child = Assert.Single(parent.Children);
        Assert.Contains(parent.Properties, property => property.Name == "Element ID" && property.Value == "2");
        Assert.Contains(child.Properties, property => property.Name == "Element ID" && property.Value == "1");
        Assert.Same(child, Assert.Single(native.Meshes).Node);

        static Element Product(int id, BuiltInCategory category, string className, GeometryData geometry) => new()
        {
            Id = id,
            CategoryId = (int)category,
            Category = category.ToString(),
            NativeRootClassName = className,
            NativeRootClassChain = [className],
            Geometry = geometry,
            SerializedCreatedPhaseId = 3,
            Parameters = [new() { Id = -1012100, Value = 3 }],
        };
    }

    [Fact]
    public void NativeModelArcKeepsItsPlaneAndTessellatesTheCircularPath()
    {
        var arc = Line(1, BuiltInCategory.OST_Lines, detail: false);
        arc.Location = null;
        arc.NativeModelArc = new()
        {
            CurveType = "Arc",
            ArcCenter = [3, 5, 7],
            ArcRadius = 2,
            ArcXDirection = [0, 1, 0],
            ArcYDirection = [0, 0, 1],
            ArcStartParameter = 0,
            ArcEndParameter = Math.PI / 2,
            StartPoint = [3, 7, 7],
            EndPoint = [3, 5, 9],
            Length = Math.PI,
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo { Elements = [arc] });
        Assert.Empty(RvtSceneReader.Read(document, new() { ModelKey = "model" }).Document.Elements);
        var scene = RvtSceneReader.Read(document, new() { ModelKey = "model", IncludeModelLinesAndReinforcement = true }).Document;
        var instance = Assert.Single(scene.Instances);
        var geometry = Assert.Single(scene.Geometries);
        Assert.Equal(SceneTopology.Lines, geometry.Topology);
        Assert.True(geometry.Vertices.Count > 2);
        var points = geometry.Vertices.Select(point => instance.Transform!.Value.Apply(point)).ToArray();
        Assert.Equal(new Vector3d(3 * 0.3048, 7 * 0.3048, 7 * 0.3048), points[0]);
        Assert.Equal(new Vector3d(3 * 0.3048, 5 * 0.3048, 9 * 0.3048), points[^1]);
        Assert.All(points, point => Assert.Equal(3 * 0.3048, point.X, 12));
        for (int i = 0; i < points.Length - 1; i++)
        {
            Assert.Equal(i, geometry.Indices[2 * i]);
            Assert.Equal(i + 1, geometry.Indices[2 * i + 1]);
            var midpoint = (points[i] + points[i + 1]) * 0.5;
            double radius = Math.Sqrt(Math.Pow(midpoint.Y - 5 * 0.3048, 2) + Math.Pow(midpoint.Z - 7 * 0.3048, 2));
            Assert.InRange(2 * 0.3048 - radius, 0, 0.001);
        }
        var native = Nwc.NwcExport.Build(scene, "model.rvt", 0, DateTime.UnixEpoch, native: true);
        Assert.Equal(geometry.Indices, Assert.Single(native.Meshes).LineIndices);
    }

    [Fact]
    public void NativeAreaReinforcementKeepsBothCopiesOfTheHostOutline()
    {
        var (area, host) = AreaReinforcement();
        var document = RvtDocument.FromInfo(new RevitFileInfo { Elements = [area, host] });
        Assert.Empty(RvtSceneReader.Read(document, new() { ModelKey = "model" }).Document.Elements);

        var scene = RvtSceneReader.Read(document, new() { ModelKey = "model", IncludeModelLinesAndReinforcement = true }).Document;
        Assert.Equal(area.Id, Assert.Single(scene.Elements).Id);
        var instance = Assert.Single(scene.Instances);
        var geometry = Assert.Single(scene.Geometries);
        Assert.Equal(SceneTopology.Lines, geometry.Topology);
        Assert.Equal(12, geometry.Indices.Count);
        var points = geometry.Vertices.Select(point => instance.Transform!.Value.Apply(point)).ToArray();
        Assert.Equal(6, points.Distinct().Count());
        Assert.Equal(new Vector3d(1 * 0.3048, 2 * 0.3048, 3 * 0.3048), points[0]);
        Assert.Equal(6 * 0.3048, points.Max(p => p.Z), 12);
        Assert.All(points.Chunk(2), pair => Assert.Equal(pair[0].Z, pair[1].Z));
        Assert.Equal(2, points.Chunk(2).Count(pair => pair[0].X != pair[1].X && pair[0].Y != pair[1].Y));
    }

    [Fact]
    public void NativeDatumsKeepTheirIdsAndHiddenReferenceGeometry()
    {
        var level = new Element
        {
            Id = 1, Name = "Level", CategoryId = (int)BuiltInCategory.OST_Levels,
            IsNativeLevel = true, SerializedFamilyId = -1, SerializedUnplacedOwnerId = -1, SerializedOwnerDbViewId = -1,
            LevelPlane = new([1, -4, 5, 0], [0, 0, 2], [0, 1, 0], [-1, 0, 0]),
        };
        var grid = new Element
        {
            Id = 2, Name = "Grid", CategoryId = (int)BuiltInCategory.OST_Grids,
            GridPlane = new([1, 0, 6, 10], [0, 0, 0], [1, 0, 0], [0, 0, 1]),
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo { Elements = [level, grid] });
        Assert.Empty(RvtSceneReader.Read(document, new() { ModelKey = "model" }).Document.Elements);
        var scene = RvtSceneReader.Read(document, new() { ModelKey = "model", IncludeDatumGeometry = true });
        Assert.Equal([1L, 2L], scene.HiddenDatumIds);
        var native = Nwc.NwcExport.Build(scene.Document, "model.rvt", 0, DateTime.UnixEpoch, native: true, scene.HiddenDatumIds.ToHashSet());
        Assert.All(native.Meshes, mesh => Assert.True(mesh.Node!.IsHidden));
        var levelMesh = native.Meshes.Single(mesh => mesh.Node!.Name == "Level");
        var levelPoints = levelMesh.GetWorldVertices().ToArray();
        Assert.Equal(new NwcIO.Model.Vector3d(0, 0.3048, 2 * 0.3048), levelPoints[levelMesh.LineIndices[0]]);
        Assert.Equal(new NwcIO.Model.Vector3d(0, 5 * 0.3048, 2 * 0.3048), levelPoints[levelMesh.LineIndices[1]]);
        Assert.Equal(levelPoints[levelMesh.LineIndices[1]], levelPoints[levelMesh.LineIndices[2]]);
        Assert.Equal(new NwcIO.Model.Vector3d(4 * 0.3048, 5 * 0.3048, 2 * 0.3048), levelPoints[levelMesh.LineIndices[3]]);
        var gridMesh = native.Meshes.Single(mesh => mesh.Node!.Name == "Grid");
        Assert.Equal(2, gridMesh.LineIndices.Count);
        Assert.All(gridMesh.GetWorldVertices(), point => Assert.Equal(2 * 0.3048, point.Z, 12));
    }

    [Fact]
    public void SweepKeepsTheStoredRadiusAndExtentsOfAStraightBar()
    {
        var segment = new RebarSegment(false, [4, 5, 6], [0, 0, 1], [], 0, 0, 10);
        var mesh = ReinforcementMeshes.Build(new RebarBars(1, 0, 10, [[segment]], ModelDiameter: 0.5));
        Assert.NotNull(mesh);

        var points = mesh.Positions.Chunk(3).ToArray();
        Assert.Equal(3.75, points.Min(p => p[0]), 12);
        Assert.Equal(4.25, points.Max(p => p[0]), 12);
        Assert.Equal(4.75, points.Min(p => p[1]), 12);
        Assert.Equal(5.25, points.Max(p => p[1]), 12);
        Assert.Equal(6, points.Min(p => p[2]), 12);
        Assert.Equal(16, points.Max(p => p[2]), 12);
        Assert.All(mesh.Indices, i => Assert.InRange(i, 0, points.Length - 1));
    }

    private static (Element Area, Element Host) AreaReinforcement()
    {
        var host = new Element
        {
            Id = 2,
            Geometry = new()
            {
                Faces = [new() { OuterVertices = [[1, 2, 3], [4, 2, 3], [1, 5, 3]], Normal = [0, 0, 1] }],
            },
        };
        var area = new Element
        {
            Id = 1,
            CategoryId = (int)BuiltInCategory.OST_AreaRein,
            Category = nameof(BuiltInCategory.OST_AreaRein),
            NativeRootClassName = "RebarSystem",
            NativeRootClassChain = ["RebarSystem"],
            SerializedHostId = host.Id,
            AreaReinforcementPlane = new([1, 2, 3], [1, 0, 0], [0, 1, 0]),
            BoundingBox = [1, 2, 3, 4, 5, 6],
        };
        return (area, host);
    }

    private static Element Line(int id, BuiltInCategory category, bool detail) => new()
    {
        Id = id,
        NativeRootClassName = "CurveElem",
        NativeRootClassChain = ["CurveElem"],
        CategoryId = (int)category,
        Category = category.ToString(),
        SerializedOwnerDbViewId = detail ? 99 : -1,
        Parameters = [new() { Id = (int)BuiltInParameter.CURVE_IS_DETAIL, StorageType = StorageType.Integer, Value = detail ? 1 : 0 }],
        Location = new() { StartPoint = [1, 2, 3], EndPoint = [3, 2, 3], Length = 2 },
    };
}
