using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Meshes;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Scene;
using Xunit;

namespace RvtIO.Tests;

/// <summary>Quantities from solids of members with a Medium level of their own, and of soffits, pads, slab edges and roofs.</summary>
public class HostSolidKindTests
{
    // The box holds 40 cubic feet at the drawn (Fine) level.
    [Theory]
    [InlineData("2022", 30d, "0.849505 m³")]
    [InlineData("2027", 30d, "1.13267 m³")]
    // which level another release measures was not compared
    [InlineData("2024", 30d, null)]
    [InlineData("2024", 40d, "1.13267 m³")]
    // the Medium level has no exact volume
    [InlineData("2022", null, null)]
    public void MemberHasTheVolumeOfTheLevelItsReleaseMeasures(string release, double? medium, string? expected)
    {
        var geometry = Box();
        geometry.Faces[2].CurvedSurface = true;
        var column = Measure("FamilyInstance", BuiltInCategory.OST_StructuralColumns, geometry, state => state.MediumMemberVolumes[1] = (medium, false));
        Assert.Equal(expected, Text(column, "Volume", release));
        Assert.Equal("1.13267 m³", Text(Measure("FamilyInstance", BuiltInCategory.OST_StructuralColumns, geometry), "Volume", release));
    }

    [Theory]
    [InlineData("2027", true, "1.13267 m³")]
    [InlineData("2027", false, "1.13267 m³")]
    [InlineData("2022", true, null)]
    [InlineData("2024", true, null)]
    public void PlacedSymbolOfAMemberIsMeasuredForRevit2027Only(string release, bool placed, string? expected)
    {
        var geometry = Box();
        if (placed) geometry.ExactMappedInstances = [new GeoInstance()];
        Assert.Equal(expected, Text(Measure("FamilyInstance", BuiltInCategory.OST_StructuralFraming, geometry), "Volume", release));
    }

    [Theory]
    [InlineData("2027", "1.13267 m³")]
    [InlineData("2022", "0.849505 m³")]
    public void StoredVolumeOfTheMediumLevelGivesWayInRevit2027(string release, string expected)
    {
        var member = Measure("FamilyInstance", BuiltInCategory.OST_StructuralFraming, Box());
        member.Parameters.Add(new Parameter
        {
            Id = (int)BuiltInParameter.HOST_VOLUME_COMPUTED, Value = 30d, StorageType = StorageType.Double, FromNativeFields = true,
        });
        Assert.Equal(expected, Text(member, "Volume", release));
    }

    [Theory]
    [InlineData("Floor", BuiltInCategory.OST_Floors, BuiltInParameter.FLOOR_ATTR_THICKNESS_PARAM)]
    [InlineData("RoofSoffit", BuiltInCategory.OST_RoofSoffit, BuiltInParameter.CEILING_THICKNESS)]
    [InlineData("BuildingPad", BuiltInCategory.OST_BuildingPad, BuiltInParameter.BUILDINGPAD_THICKNESS)]
    public void ThicknessHasTheParameterOfItsKind(string recordClass, BuiltInCategory category, BuiltInParameter expected) =>
        Assert.Equal("revit:bip:" + (int)expected, Assert.Single(Properties(Measure(recordClass, category, Box())), p => p.Name == "Thickness").Key);

    [Theory]
    [InlineData("RoofSoffit")]
    [InlineData("BuildingPad")]
    public void SoffitAndPadAreMeasuredAsSlabs(string recordClass)
    {
        var element = Measure(recordClass, BuiltInCategory.OST_RoofSoffit, Box());
        Assert.Equal(["Volume", "Area", "Perimeter", "Thickness"], Names(element));
    }

    [Fact]
    public void OnlyASlabEdgeAmongSweepsHasAVolume()
    {
        Assert.Equal(["Volume"], Names(Measure("SweepHost", BuiltInCategory.OST_EdgeSlab, Box())));
        Assert.Null(Measure("SweepHost", BuiltInCategory.OST_Cornices, Box()).SolidSizes);
    }

    [Fact]
    public void RoofTakesTheThicknessOfItsTypeLayers()
    {
        var roof = Measure("Roof", BuiltInCategory.OST_Roofs, Box(), state =>
        {
            state.SystemOccurrenceTypeIds[1] = (1, 3524, 500);
            state.CompoundLayers[500] = [new CompoundLayer { ThicknessFt = 0.5 }, new CompoundLayer { ThicknessFt = 0.25 }];
        });
        Assert.Equal(0.75, roof.SolidSizes!.Thickness);
        Assert.Equal(["Volume", "Thickness"], Names(roof));
        Assert.Equal("revit:bip:" + (int)BuiltInParameter.ROOF_ATTR_THICKNESS_PARAM, Assert.Single(Properties(roof), p => p.Name == "Thickness").Key);
    }

    // Only whether the file is read by its own class schema counts here.
    private static readonly FileSchema OwnSchema = FileSchema.Parse([.. new byte[2], 10, 0, .. "Identifier"u8, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0,
        6, 0, 0, 0, .. "m_id64"u8, 11, 0, 0, 0, 0, 0, 0, 0, .. new byte[8]])!;

    // The Medium level is not decoded in such a read, and only flat faces have no fillets for it to leave out.
    [Theory]
    [InlineData(false, "1.13267 m³")]
    [InlineData(true, null)]
    public void CurvedMemberOfAReadByTheOwnSchemaHasNoVolumeInRevit2022(bool ownSchema, string? expected)
    {
        var geometry = Box();
        geometry.Faces[2].CurvedSurface = true;
        var column = Measure("FamilyInstance", BuiltInCategory.OST_StructuralColumns, geometry,
            state => state.WideSchema = ownSchema ? OwnSchema : null);
        Assert.Equal(expected, Text(column, "Volume", "2022"));
    }

    // The detail condition is read while the decoded blocks are at hand; a source read releases them before it measures.
    [Theory]
    [InlineData(false, false, false, "1.13267 m³")]
    [InlineData(false, false, true, "1.13267 m³")]
    [InlineData(true, false, false, null)]
    [InlineData(true, false, true, null)]
    [InlineData(true, true, false, null)]
    [InlineData(true, true, true, null)]
    public void APlanarMemberCannotUseFineVolumeWhenDetailWasSkipped(bool conditional, bool placed, bool released, string? expected)
    {
        var geometry = Box();
        var member = Measure("FamilyInstance", BuiltInCategory.OST_StructuralFraming, geometry, state =>
        {
            state.WideSchema = OwnSchema;
            state.ReadSourceSceneGeometry = true;
            var fine = Tetrahedron(40);
            if (placed)
            {
                fine.Instances = [new GRepInstance { SymbolElemId = 2, Transform = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0] }];
                state.GrepBlocks[2] = new GRepData { HasDetailLevelAlternatives = conditional };
            }
            else fine.HasDetailLevelAlternatives = conditional;
            state.GrepBlocks[1] = fine;
        }, sceneOnly: true, readMediumFirst: true, releaseBlocksAfterMediumRead: released);
        Assert.Equal(expected, Text(member, "Volume", "2024"));
        Assert.Equal("1.13267 m³", Text(member, "Volume", "2027"));
    }

    [Fact]
    public void FacesLeftToDemandAreMeasuredAndStayLeft()
    {
        var geometry = Box();
        geometry.ExactMappedInstances = [new GeoInstance()];
        var faces = geometry.Faces;
        geometry.LeaveFacesToDemand(new(faces.Count, false, false, null), () => faces);
        var beam = Measure("FamilyInstance", BuiltInCategory.OST_StructuralFraming, geometry, state => state.WideSchema = OwnSchema);
        Assert.Equal("1.13267 m³", Text(beam, "Volume", "2027"));
        beam.CurveDriverLineDirection = (1, 0, 0);
        beam.FramingCopingDistance = -1;
        Assert.Equal("3048 mm", Text(beam, "Cut Length", "2027"));
        Assert.NotNull(geometry.FacesOnDemand);
    }

    // The one shell gives the volume where the nodes keep none, but not beside a node that is only displayed.
    [Theory]
    [InlineData(false, "1.13267 m³")]
    [InlineData(true, null)]
    public void FacesLeftToDemandKeepTheirDisplayedNodes(bool displayedNode, string? expected)
    {
        var geometry = Box();
        geometry.NodeMeasures = null;
        geometry.ExactMappedInstances = [new GeoInstance()];
        if (displayedNode) geometry.GhostNodes = [(5, 0, 0)];
        var faces = geometry.Faces;
        geometry.LeaveFacesToDemand(new(faces.Count, false, false, null), () => faces);
        var beam = Measure("FamilyInstance", BuiltInCategory.OST_StructuralFraming, geometry, state => state.WideSchema = OwnSchema);
        Assert.Equal(expected, Text(beam, "Volume", "2027"));
    }

    [Fact]
    public void MediumVolumeOfAClosedBodyIsItsNodeIntegral()
    {
        var geometry = Box();
        geometry.NodeMeasures = [new MeshNodeMeasure(0, 0, 30)];
        Assert.Equal(30, ElementBuilder.ClosedBodyVolume(geometry)!.Value, 6);
    }

    [Fact]
    public void MediumVolumeOfAClosedBodyWithoutIntegralIsItsShellVolume()
    {
        var geometry = Box();
        geometry.NodeMeasures = null;
        Assert.Equal(40, ElementBuilder.ClosedBodyVolume(geometry)!.Value, 6);
    }

    [Fact]
    public void MediumVolumeOfAnOpenShellIsUnknown()
    {
        // The integral of the node is there, but the shell is missing a face: it is not a body.
        var geometry = Box();
        geometry.NodeMeasures = [new MeshNodeMeasure(0, 0, 30)];
        geometry.Faces.RemoveAt(5);
        geometry.BrepSolids = [new GeoBrepSolid { FaceIndices = [0, 1, 2, 3, 4], IsClosed = false }];
        Assert.Null(ElementBuilder.ClosedBodyVolume(geometry));
    }

    [Fact]
    public void MediumVolumeIsReadFromTheMediumBlockOfAMember()
    {
        var fine = Tetrahedron(40);
        fine.Medium = Tetrahedron(30);
        var state = new ParsingState();
        state.GrepBlocks[1] = fine;
        ElementBuilder.ReadMediumVolume(new Element { Id = 1, CategoryId = (int)BuiltInCategory.OST_StructuralFraming, Geometry = Box() }, state);
        Assert.Equal(30, state.MediumMemberVolumes[1].Volume!.Value, 9);
    }

    [Theory]
    [InlineData("unresolved symbol")]
    [InlineData("untriangulated face")]
    [InlineData("clipped symbol")]
    [InlineData("placed box")]
    public void IncompleteBodyHasNoVolume(string gap)
    {
        // the box that is there is closed and keeps its integral
        var geometry = Box();
        if (gap == "unresolved symbol") geometry.UnresolvedSymbol = true;
        if (gap == "untriangulated face") geometry.UntriangulatedFaces = 1;
        if (gap == "clipped symbol") geometry.PlacedSymbolClipped = true;
        if (gap == "placed box") geometry.PlacedSymbolBox = true;
        Assert.Null(ElementBuilder.ClosedBodyVolume(geometry));
        Assert.Null(Measure("FamilyInstance", BuiltInCategory.OST_StructuralFraming, geometry).SolidSizes);
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public void MediumBodyWithAMissingPartHasNoVolume(bool missingSymbol, bool untriangulated, bool measured)
    {
        var fine = Tetrahedron(40);
        fine.Medium = Tetrahedron(30);
        if (missingSymbol) fine.Medium.Instances = [new GRepInstance { SymbolElemId = 999, Transform = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0] }];
        if (untriangulated) fine.Medium.UntriangulatedFaces = 1;
        var state = new ParsingState();
        state.GrepBlocks[1] = fine;
        ElementBuilder.ReadMediumVolume(new Element { Id = 1, CategoryId = (int)BuiltInCategory.OST_StructuralFraming, Geometry = Box() }, state);
        Assert.Equal(measured, state.MediumMemberVolumes[1].Volume != null);
    }

    [Theory]
    [InlineData("2022", false, false, false, "0.849505 m³")]
    [InlineData("2022", true, false, false, "0.849505 m³")]
    [InlineData("2027", true, false, false, null)]
    [InlineData("2024", true, false, false, null)]
    // Revit 2022 symbols can be out of date, at either level
    [InlineData("2022", true, true, false, null)]
    [InlineData("2022", false, true, false, null)]
    [InlineData("2022", true, false, true, null)]
    public void MediumVolumeDoesNotDependOnTheFineCap(string release, bool openFine, bool mediumPlaced, bool finePlaced, string? expected)
    {
        var geometry = Box();
        if (openFine)
        {
            geometry.Faces.RemoveAt(5);
            geometry.BrepSolids = [new GeoBrepSolid { FaceIndices = [0, 1, 2, 3, 4], IsClosed = false }];
        }
        if (finePlaced) geometry.ExactMappedInstances = [new GeoInstance()];
        var beam = Measure("FamilyInstance", BuiltInCategory.OST_StructuralFraming, geometry,
            state => state.MediumMemberVolumes[1] = (30d, mediumPlaced));
        Assert.Equal(expected, Text(beam, "Volume", release));
    }

    [Fact]
    public void MemberWithoutAWholeBodyAtEitherLevelHasNoSizes()
    {
        var geometry = Box();
        geometry.UntriangulatedFaces = 1;
        Assert.Null(Measure("FamilyInstance", BuiltInCategory.OST_StructuralFraming, geometry,
            state => state.MediumMemberVolumes[1] = (null, false)).SolidSizes);
    }

    [Fact]
    public void CeilingListsNoThicknessOfItsSolid() =>
        Assert.DoesNotContain("Thickness", Names(Measure("Ceiling", BuiltInCategory.OST_Ceilings, Box())));

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public void ProfileRoofThicknessNeedsOneTypeBlock(int blocks, bool listed)
    {
        var roof = Measure("ProfileRoof", BuiltInCategory.OST_Roofs, Box(), state =>
        {
            state.SystemOccurrenceTypeIds[1] = (blocks, 3524, 500);
            state.CompoundLayers[500] = [new CompoundLayer { ThicknessFt = 0.5 }];
        });
        Assert.Equal(listed, Properties(roof).Any(p => p.Key == "revit:bip:" + (int)BuiltInParameter.ROOF_ATTR_THICKNESS_PARAM));
    }

    [Fact]
    public void RoofWithALayerOfUnsetWidthHasNoThickness()
    {
        var roof = Measure("Roof", BuiltInCategory.OST_Roofs, Box(), state =>
        {
            state.SystemOccurrenceTypeIds[1] = (1, 3524, 500);
            state.CompoundLayers[500] = [new CompoundLayer { ThicknessFt = 0.5 }, new CompoundLayer { ThicknessFt = 1e30 }];
        });
        Assert.Equal(["Volume"], Names(roof));
    }

    [Fact]
    public void CurvedRoofHasNoVolume()
    {
        var geometry = Box();
        geometry.Faces[2].CurvedSurface = true;
        Assert.Null(Measure("Roof", BuiltInCategory.OST_Roofs, geometry).SolidSizes!.Volume);
    }

    private static Element Measure(string recordClass, BuiltInCategory category, GeometryData geometry, Action<ParsingState>? set = null, bool sceneOnly = false,
        bool readMediumFirst = false, bool releaseBlocksAfterMediumRead = false)
    {
        var element = new Element
        {
            Id = 1, NativeRootClassName = recordClass, CategoryId = (int)category, Geometry = geometry, CutOutSteps = new HostCutSteps(),
        };
        var state = new ParsingState { SceneOnly = sceneOnly };
        set?.Invoke(state);
        // The reader reads the Medium level while the blocks are at hand, then may release them before the measurement.
        if (readMediumFirst) ElementBuilder.ReadMediumVolume(element, state);
        if (releaseBlocksAfterMediumRead) state.ReleaseDecodedGeometry();
        ElementBuilder.MeasureHostSolids(element, state);
        return element;
    }

    private static string? Text(Element element, string name, string release) =>
        Properties(element, release).SingleOrDefault(property => property.Name == name)?.Value.Text;

    private static IReadOnlyList<IOScene.SceneProperty> Properties(Element element, string? release = null) =>
        [.. new SceneParameters(RvtDocument.FromInfo(new RevitFileInfo { Elements = [element], Metadata = new() { RevitVersion = release }, ConnectedMembers = new HashSet<int>() }))
            .Read(element, isType: false)];

    private static List<string> Names(Element element) =>
        Properties(element).Select(property => property.Name).Where(name => name is "Volume" or "Area" or "Perimeter" or "Thickness").ToList();

    // A closed tetrahedron: a body must be a closed shell to have a volume.
    private static GRepData Tetrahedron(double volume) => new()
    {
        Faces =
        [
            new GRepFace { Vertices = [[0, 0, 0], [1, 0, 0], [0, 1, 0]], Origin = [0, 0, 0], XVector = [0, 0, 1] },
            new GRepFace { Vertices = [[0, 0, 0], [1, 0, 0], [0, 0, 1]], Origin = [0, 0, 0], XVector = [0, 0, 1] },
            new GRepFace { Vertices = [[0, 0, 0], [0, 1, 0], [0, 0, 1]], Origin = [0, 0, 0], XVector = [0, 0, 1] },
            new GRepFace { Vertices = [[1, 0, 0], [0, 1, 0], [0, 0, 1]], Origin = [0, 0, 0], XVector = [0, 0, 1] },
        ],
        Solids = [new GRepSolid { FaceIndices = [0, 1, 2, 3], IsClosed = true }],
        NodeMeasures = [new MeshNodeMeasure(0, 0, volume)],
    };

    /// <summary>A closed box of 10 x 4 x 1, wound outward, with the volume of its geometry node.</summary>
    private static GeometryData Box()
    {
        double[][] p = [[0, 0, 0], [10, 0, 0], [10, 4, 0], [0, 4, 0], [0, 0, 1], [10, 0, 1], [10, 4, 1], [0, 4, 1]];
        int[][] loops = [[0, 3, 2, 1], [4, 5, 6, 7], [0, 1, 5, 4], [1, 2, 6, 5], [2, 3, 7, 6], [3, 0, 4, 7]];
        return new GeometryData
        {
            Faces = loops.Select(loop => new GeoFace { PlaneSurface = true, OuterVertices = loop.Select(i => (double[])p[i].Clone()).ToList() }).ToList(),
            BrepSolids = [new GeoBrepSolid { FaceIndices = [0, 1, 2, 3, 4, 5], IsClosed = true }],
            NodeMeasures = [new MeshNodeMeasure(0, 0, 40)],
        };
    }
}
