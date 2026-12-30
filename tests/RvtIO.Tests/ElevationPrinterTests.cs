using RvtIO.BuiltIns;
using RvtIO.Geometry.Meshing;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Pdf;
using RvtIO.Print;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The elevation printer (src/RvtIO/Print/ElevationPrinter): the direction from the view name, the projected
/// faces of the model and the composer placing an elevation on a sheet.</summary>
public class ElevationPrinterTests
{
    private const double FeetToMillimetres = 304.8;

    [Theory]
    [InlineData(1, 2, true)]
    [InlineData(0.5, 2, false)]
    [InlineData(1, 3, false)]
    public void TangentCylinderBlends_RequireTwoTangentPlanesOnSharedEdges(double height, int edge, bool expected)
    {
        static Loop Boundary(int marker, double y, double z) => new()
        {
            Coedges = [new MeshCoedge
            {
                EdgeMarker = marker, Start = [0, y, z], End = [1, y, z],
                Curve = new MeshCurve { Kind = CurveKind.Line, Lo = 0, Hi = 1 },
            }],
        };
        var fillet = new BrFace
        {
            Marker = 10, SurfaceKind = SurfaceKind.Cylinder, Loops = [Boundary(1, 1, 0), Boundary(2, 0, 1)],
            Cylinder = new CylinderSurface
            {
                Radius = 1, Origin = [0, 0, 0], Axis = [1, 0, 0], Ref = [0, 1, 0],
                UScale = 1, AngleLo = 0, AngleHi = Math.PI / 2, HeightLo = 0, HeightHi = 1,
            },
        };
        var side = new BrFace
        {
            Marker = 11, SurfaceKind = SurfaceKind.Plane, Loops = [Boundary(1, 1, 0)],
            Plane = new PlaneSurface { Origin = [0, 1, 0], U = [1, 0, 0], V = [0, 0, 1] },
        };
        var top = new BrFace
        {
            Marker = 12, SurfaceKind = SurfaceKind.Plane, Loops = [Boundary(edge, 0, height)],
            Plane = new PlaneSurface { Origin = [0, 0, height], U = [1, 0, 0], V = [0, 1, 0] },
        };

        var seams = ElevationPrinter.FurnitureFilletSeams([fillet, side, top],
            [1, 0, 0, 0, 1, 0, 0, 0, 1, 10, 0, 0]);

        Assert.Equal(expected, seams != null);
        if (seams != null)
        {
            var (start, end) = Assert.Single(seams[11]);
            Assert.Equal(10 * FeetToMillimetres, start.X, 6);
            Assert.Equal(11 * FeetToMillimetres, end.X, 6);
            Assert.Equal(FeetToMillimetres, start.Y, 6);
            Assert.Single(seams[12]);
        }
    }

    [Theory]
    [InlineData(0, 2, 7, true)]
    [InlineData(0, 7, 2, true)]
    [InlineData(0.02, 2, 7, false)]
    [InlineData(0, -1, 7, false)]
    public void FurnitureFilletSeam_MatchesSubdivisionsAtTheSameDepth(double depth, double from, double to, bool expected)
    {
        Assert.Equal(expected, ElevationPrinter.IsOnFurnitureFilletSeam(
            new(from, depth, 0), new(to, depth, 0), new(0, 0, 0), new(10, 0, 0)));
    }

    private static void Add(Element element, BuiltInParameter id, StorageType storage, object value) =>
        element.Parameters.Add(BipHelpers.MakeBipParam((int)id, id.ToString(), storage, value));

    [Theory]
    [InlineData(false, "Member Beam (Family)")]
    [InlineData(true, "Member\n Beam (Family)")]
    public void StructuralTagText_UsesTheSavedParameterOrderAndSeparators(bool lineBreak, string expected)
    {
        var target = new Element { FamilyName = "Beam" };
        var type = new Element();
        Add(type, BuiltInParameter.ALL_MODEL_TYPE_NAME, StorageType.String, "Member");
        int typeName = (int)BuiltInParameter.ALL_MODEL_TYPE_NAME;
        int familyName = (int)BuiltInParameter.ALL_MODEL_FAMILY_NAME;
        var label = new TfBlockDeserializer.TitleBlockLabel(0, 0, 0, 0, 1, 1, 0, 0.01, 0.05, 1, 0x2481,
            typeName, "", "")
        {
            Parameters = [new(typeName, "", "", null, 1, false, false),
                new(familyName, "", " (Family)", null, 1, lineBreak, false)],
        };

        Assert.Equal(expected, ElevationPrinter.StructuralTagText(label, target, type));
        Assert.Null(ElevationPrinter.StructuralTagText(label, target, null));
    }

    [SkippableTheory]
    [InlineData(10, 13, 30, 14, true)]
    [InlineData(55, 15, 50, 14, true)]
    [InlineData(42, 30, 40, 22, true)]
    [InlineData(39, 1, 40, 6, true)]
    [InlineData(42, 30, 40, 22, false)]
    public void DrawStructuralSectionTags_AttachesHorizontalLeaderToTheSavedBox(
        double elbowX, double elbowY, double endX, double endY, bool matchingCenter)
    {
        var font = PdfFonts.TryFind(out _) ?? throw new SkipException("No TrueType font was found on this machine.");
        const int viewId = 10, targetId = 20, typeId = 21, symbolId = 30;
        const int tagCategory = (int)BuiltInCategory.OST_StructuralFramingTags;
        var view = ElevationView(viewId, "Section", 100);
        view.ViewAnnotationCropActive = false;
        var target = new Element
        {
            Id = targetId, TypeId = typeId, CategoryId = (int)BuiltInCategory.OST_StructuralFraming,
            BoundingBox = [2, 30, 6, 10, 50, 22],
        };
        var type = new Element { Id = typeId };
        Add(type, BuiltInParameter.ALL_MODEL_TYPE_NAME, StorageType.String, "Beam");
        var label = new TfBlockDeserializer.TitleBlockLabel(0, 0, 0, 0, 1, 1, 0, 0.01, 0.05, 1, 0x2481,
            (int)BuiltInParameter.ALL_MODEL_TYPE_NAME, "", "");
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [view, target, type],
            StructuralSectionTags = new Dictionary<int, List<RevitFileInfo.StructuralSectionTag>>
            {
                [viewId] = [new(40, targetId, symbolId, tagCategory, [6, 80, elbowY], false, null,
                    [0, elbowX - 80, 0], [6, matchingCenter ? 40 : 41, 14])],
            },
            StructuralSectionTagStyles = new Dictionary<int, RevitFileInfo.StructuralSectionTagStyle>
                { [symbolId] = new(label, 8, false, 0, 0, 0) },
        });
        var crop = new ViewCropFrame(0, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], 0, 0, 100, 100, true);
        var page = new PdfDocument { Font = font }.AddPage(PdfPageSize.A3);
        ElevationPrinter.DrawStructuralSectionTags(page, document, view, crop, FeetToMillimetres, 0, 0, 0, 0);

        var expected = new PdfDocument { Font = font }.AddPage(PdfPageSize.A3);
        if (matchingCenter)
        {
            double halfWidth = page.MeasureText("Beam", 8 * 25.4 / 72) / 2;
            expected.DrawLine(80 - halfWidth, elbowY, elbowX, elbowY, 0.1);
            expected.DrawLine(elbowX, elbowY, endX, endY, 0.1);
            Assert.StartsWith(expected.Content, page.Content);
        }
        else
        {
            Assert.Contains("BT /F2", page.Content);
            Assert.DoesNotContain(" l S\n", page.Content);
        }
    }

    [Theory]
    [InlineData("South", "south")]
    [InlineData("North Elevation", "north")]
    [InlineData("East", "east")]
    [InlineData("West", "west")]
    [InlineData("Longitudinal Section", "section")]
    [InlineData("Level 1", null)]
    public void DirectionOf_ReadsTheCompassName(string name, string? expected) =>
        Assert.Equal(expected, ElevationPrinter.DirectionOf(name));

    private static Element ElevationView(int id, string name, int scale)
    {
        var view = new Element { Id = id, CategoryId = (int)BuiltInCategory.OST_Views, NativeRecordClass = 1016 };
        Add(view, BuiltInParameter.VIEW_NAME, StorageType.String, name);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, scale);
        return view;
    }

    [SkippableTheory]
    [InlineData(false, 0, true)]
    [InlineData(true, 0, false)]
    [InlineData(false, (int)BuiltInCategory.OST_ElectricalEquipment, false)]
    [InlineData(false, (int)BuiltInCategory.OST_ElectricalEquipmentTags, false)]
    public void DrawElectricalEquipmentTags_ProjectsTheSavedHeadAndChecksVisibility(
        bool hideEquipment, int hiddenCategory, bool printed)
    {
        var font = PdfFonts.TryFind(out _) ?? throw new SkipException("No TrueType font was found on this machine.");
        const int viewId = 10, equipmentId = 20, symbol = 30;
        var view = ElevationView(viewId, "East", 50);
        view.ViewAnnotationCropActive = false;
        var equipment = new Element { Id = equipmentId, CategoryId = (int)BuiltInCategory.OST_ElectricalEquipment };
        Add(equipment, BuiltInParameter.RBS_ELEC_PANEL_NAME, StorageType.String, "PNL");
        var label = new TfBlockDeserializer.TitleBlockLabel(0, 0, 0, 0, 1, 1, 0, 0.01, 0.08, 1, 0x480,
            (int)BuiltInParameter.RBS_ELEC_PANEL_NAME, "", "");
        var style = new RevitFileInfo.PlanOpeningTagStyle(label, 10, [], []);
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [view, equipment],
            ElectricalEquipmentTags = new Dictionary<int, List<RevitFileInfo.ElectricalEquipmentTag>>
                { [viewId] = [new(equipmentId, symbol, 2, -3, 7)] },
            PlanOpeningTagStyles = new Dictionary<int, RevitFileInfo.PlanOpeningTagStyle> { [symbol] = style },
            TitleBlockCapHeightsFeet = new Dictionary<int, double> { [label.AttrId] = 2.5 / FeetToMillimetres },
            ViewHiddenElements = new Dictionary<int, HashSet<int>> { [viewId] = hideEquipment ? [equipmentId] : [] },
            ViewHiddenCategories = new Dictionary<int, HashSet<int>> { [viewId] = [hiddenCategory] },
        });
        var crop = new ViewCropFrame(0, 0, 0, [0, -1, 0], [0, 0, 1], [1, 0, 0], 0, 0, 10, 10, true);
        var page = new PdfDocument { Font = font }.AddPage(PdfPageSize.A3);
        ElevationPrinter.DrawElectricalEquipmentTags(page, document, view, crop, 50, 10, 20, 200, 500);

        var expected = new PdfDocument { Font = font }.AddPage(PdfPageSize.A3);
        if (printed)
            expected.DrawText("PNL", 10 + (3 * FeetToMillimetres - 200) / 50,
                20 + (7 * FeetToMillimetres - 500) / 50 - 1.25, 10 * 25.4 / 72, PdfTextAlignment.Center);
        Assert.Equal(expected.Content, page.Content);
    }

    private static Element WallWithFace(int id)
    {
        var face = new GeoFace
        {
            Origin = [0, 0, 0],
            XVector = [1, 0, 0],
            YVector = [0, 0, 1],
            Normal = [0, 1, 0],
            OuterVertices =
            [
                [0, 0, 0], [4, 0, 0], [4, 0, 3], [0, 0, 3],
            ],
        };
        return new Element
        {
            Id = id,
            CategoryId = (int)BuiltInCategory.OST_Walls,
            Geometry = new GeometryData { Faces = [face] },
        };
    }

    // An elevation or a 3D view printed on its own, not placed on a sheet, is drawn in its own phase.
    [Theory]
    [InlineData("DBViewSection", "South")]
    [InlineData("DBView3d", "Massing")]
    public void Render_OfAViewOnItsOwnDrawsTheViewsPhase(string viewClass, string name)
    {
        string Print(int? secondWallPhase, int firstWallPhase = 10)
        {
            var view = new Element
            {
                Id = 900, CategoryId = (int)BuiltInCategory.OST_Views, NativeRootClassName = viewClass,
                NativeStoredParameterIds = [(int)BuiltInParameter.VIEW_PHASE, (int)BuiltInParameter.VIEW_PHASE_FILTER],
            };
            Add(view, BuiltInParameter.VIEW_NAME, StorageType.String, name);
            Add(view, BuiltInParameter.VIEW_PHASE, StorageType.ElementId, 20);
            Add(view, BuiltInParameter.VIEW_PHASE_FILTER, StorageType.ElementId, 800);
            var filter = new Element { Id = 800, SerializedPhaseStatusPresentation = [0, 0, 2, 2, 1, 2, 0] };
            var wall = QuadWall(600, [[0, 0, 0], [4, 0, 0], [4, 0, 3], [0, 0, 3]], [0, -1, 0]);
            wall.SerializedCreatedPhaseId = firstWallPhase;
            List<Element> elements = [view, filter, wall];
            if (secondWallPhase is int phase)
            {
                var second = QuadWall(601, [[6, 0, 0], [9, 0, 0], [9, 0, 5], [6, 0, 5]], [0, -1, 0]);
                second.SerializedCreatedPhaseId = phase;
                elements.Add(second);
            }
            var document = Document([.. elements]);
            document.RawData.SerializedProjectPhaseIds = [10, 20, 30];
            return PdfTestContent.Read(ViewPrinter.Render(document, [900]));
        }

        Assert.Contains("1 J\n", Print(null));
        Assert.NotEqual(Print(null), Print(20));
        Assert.Equal(Print(null), Print(30));
        // Nothing exists in the view's phase yet: the view still prints its page.
        Assert.Contains("/Type /Page", Print(null, firstWallPhase: 30));
    }

    private static Element QuadWall(int id, double[][] vertices, double[] normal,
        int category = (int)BuiltInCategory.OST_Walls)
    {
        var face = new GeoFace
        {
            Origin = [0, 0, 0],
            XVector = [1, 0, 0],
            YVector = [0, 0, 1],
            Normal = [normal[0], normal[1], normal[2]],
            OuterVertices = vertices.Select(v => new[] { v[0], v[1], v[2] }).ToList(),
        };
        return new Element
        {
            Id = id,
            CategoryId = category,
            Geometry = new GeometryData { Faces = [face] },
        };
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void Collect_ProjectsTheVerifiedOutlineOfARoundFoundationInLitElevations(bool circularCaps, bool lit)
    {
        var view = SectionView(910, [0, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        var centre = new[] { -4d, 1d, -2d };
        double corner = Math.Sqrt(0.5);
        double[][] bottom =
        [
            [-4 - corner, 1 - corner, -2], [-4 + corner, 1 - corner, -2],
            [-4 + corner, 1 + corner, -2], [-4 - corner, 1 + corner, -2],
        ];
        var top = bottom.Select(point => new[] { point[0], point[1], 0d }).ToArray();
        var faces = new List<GeoFace>
        {
            new() { PlaneSurface = true, Normal = [0, 0, -1], OuterVertices = [.. bottom] },
            new() { PlaneSurface = true, Normal = [0, 0, 1], OuterVertices = [.. top] },
        };
        double[][] normals = [[0, -1, 0], [1, 0, 0], [0, 1, 0], [-1, 0, 0]];
        for (int i = 0; i < bottom.Length; i++)
        {
            int next = (i + 1) % bottom.Length;
            faces.Add(new()
            {
                CurvedSurface = true, Normal = normals[i], GeometryNode = 11, SourceFace = 11u + (uint)i / 2,
                RenderStyleId = 10,
                AnalyticCylinderAxis = [0, 0, 1], AnalyticCylinderOrigin = centre, AnalyticCylinderRadius = 1,
                OuterVertices = [bottom[i], bottom[next], top[next], top[i]],
            });
        }
        if (!circularCaps) faces[0].OuterVertices![0] = [-4, 1, -2];
        const int category = (int)BuiltInCategory.OST_StructuralFoundation;
        var pile = new Element
        {
            Id = 911, CategoryId = category,
            Geometry = new()
            {
                Faces = faces, BrepSolids = [new() { IsClosed = true, FaceIndices = [0, 1, 2, 3, 4, 5] }],
                MeshNodes = [new GeometryNode(11, 0,
                    [
                        new BrFace { Marker = 11, SurfaceKind = SurfaceKind.Cylinder, Loops = [] },
                        new BrFace { Marker = 12, SurfaceKind = SurfaceKind.Cylinder, Loops = [] },
                    ], 1)],
            },
        };
        var document = Document(view, pile);
        document.RawData.OpaqueViewsWithSurfacePatterns = new HashSet<int> { view.Id };
        if (lit)
            document.RawData.ViewGroundShadows = new Dictionary<int, (double, double, int, int)>
                { [view.Id] = (Math.PI, Math.PI / 4, 1, 60) };

        var content = Assert.IsType<ElevationPrinter.ElevationContent>(ElevationPrinter.Collect(document, "east", planeView: view));
        if (circularCaps && lit)
        {
            var face = Assert.Single(content.Faces);
            Assert.Equal(0, face.Points.Min(point => point.X), 6);
            Assert.Equal(2 * FeetToMillimetres, face.Points.Max(point => point.X), 6);
            Assert.Equal(2, content.Edges.Count(edge => edge.CategoryId == category && Math.Abs(edge.X2 - edge.X1) < 1e-6));
        }
        else
        {
            Assert.NotEmpty(content.Faces);
            Assert.All(content.Faces, face => Assert.All(face.Points,
                point => Assert.InRange(point.X, (1 - corner) * FeetToMillimetres, (1 + corner) * FeetToMillimetres)));
        }

        if (circularCaps && lit)
        {
            faces[1].GInfoFlags = 0x000882E4;
            var withoutCap = Assert.IsType<ElevationPrinter.ElevationContent>(ElevationPrinter.Collect(document, "east", planeView: view));
            Assert.Equal(2 * FeetToMillimetres, Assert.Single(withoutCap.Faces).Points.Max(point => point.X), 6);
            Assert.Equal(PageContent(content), PageContent(withoutCap));

            foreach (var face in faces) face.GInfoFlags = 0x000882E4;
            Assert.Null(ElevationPrinter.Collect(document, "east", planeView: view));

            static string PageContent(ElevationPrinter.ElevationContent elevation)
            {
                var page = new PdfDocument().AddPage(PdfPageSize.A4);
                ElevationPrinter.DrawContent(page, elevation, 100, 100, 100);
                return page.Content;
            }
        }
    }

    [Theory]
    [InlineData(true, 0x0000ff)]
    [InlineData(true, 0)]
    [InlineData(false, 0x0000ff)]
    public void Collect_MapsTheSurfacePatternOfARoundFoundationOntoItsCylinderInADetailSection(bool detail, int ink)
    {
        const int material = 912, pattern = 913;
        var view = SectionView(910, [0, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 50);
        var crop = new ViewCropFrame(0, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -3, -4, 3, 2, true);
        view.ViewCrop = crop;
        var centre = new[] { -4d, 1d, -2d };
        double corner = Math.Sqrt(0.5);
        double[][] bottom =
        [
            [-4 - corner, 1 - corner, -2], [-4 + corner, 1 - corner, -2],
            [-4 + corner, 1 + corner, -2], [-4 - corner, 1 + corner, -2],
        ];
        var top = bottom.Select(point => new[] { point[0], point[1], 0d }).ToArray();
        var faces = new List<GeoFace>
        {
            new() { PlaneSurface = true, Normal = [0, 0, -1], OuterVertices = [.. bottom] },
            new() { PlaneSurface = true, Normal = [0, 0, 1], OuterVertices = [.. top] },
        };
        double[][] normals = [[0, -1, 0], [1, 0, 0], [0, 1, 0], [-1, 0, 0]];
        for (int i = 0; i < bottom.Length; i++)
        {
            int next = (i + 1) % bottom.Length;
            faces.Add(new()
            {
                CurvedSurface = true, Normal = normals[i], GeometryNode = 11, SourceFace = 11u + (uint)i / 2,
                RenderStyleId = material,
                AnalyticCylinderAxis = [0, 0, 1], AnalyticCylinderOrigin = centre, AnalyticCylinderRadius = 1,
                OuterVertices = [bottom[i], bottom[next], top[next], top[i]],
            });
        }
        var pile = new Element
        {
            Id = 911, CategoryId = (int)BuiltInCategory.OST_StructuralFoundation,
            Geometry = new()
            {
                Faces = faces, BrepSolids = [new() { IsClosed = true, FaceIndices = [0, 1, 2, 3, 4, 5] }],
                MeshNodes = [new GeometryNode(11, 0,
                    [
                        new BrFace { Marker = 11, SurfaceKind = SurfaceKind.Cylinder, Loops = [] },
                        new BrFace { Marker = 12, SurfaceKind = SurfaceKind.Cylinder, Loops = [] },
                    ], 1)],
            },
        };
        var document = Document(view, pile);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        document.RawData.OpaqueViewsWithSurfacePatterns = new HashSet<int> { view.Id };
        var grid = new TfBlockDeserializer.PatternGrid(0, 0, 0, 0, 0.01, [0.001, 0.01], Target: 0, Orientation: 0);
        document.RawData.MaterialPatterns = new Dictionary<int, (int, int, int?)> { [material] = (-1, pattern, ink) };
        document.RawData.FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
            { [pattern] = ("Surface", [grid]) };

        var content = Assert.IsType<ElevationPrinter.ElevationContent>(ElevationPrinter.Collect(document, "section",
            planeView: view, isDetail: detail, cropWindow: detail ? SheetComposer.CropContentRect(crop) : null,
            viewportScale: 50));

        if (!detail)
        {
            Assert.Equal(0, content.Hatch?.DashedFaces.Count ?? 0);
            return;
        }
        var hatch = Assert.Single(content.Hatch!.DashedFaces).Value;
        Assert.Same(grid, Assert.Single(hatch.Grids));
        PdfColor? expectedInk = ink == 0 ? null : new PdfColor(1, 0, 0);
        Assert.Equal(expectedInk, hatch.Color);
        var shaft = Assert.IsType<ElevationPrinter.RoundShaft>(hatch.Shaft);
        Assert.Equal(FeetToMillimetres, shaft.CenterX, 6);
        Assert.Equal(FeetToMillimetres, shaft.Radius, 6);
        // The drafting grid starts at the radial projection of the view origin: 4 ft deep and 1 ft across.
        Assert.Equal((1 + Math.Atan2(-1, 4)) * FeetToMillimetres, shaft.AnchorX, 6);

        // The dashes of a coloured pattern print in its saved colour, not in black.
        var page = new PdfDocument().AddPage(PdfPageSize.A4);
        ElevationPrinter.DrawContent(page, content, 50, 100, 100);
        Assert.Equal(ink != 0, page.Content.Contains("1 0 0 rg"));
    }

    [Theory]
    [InlineData(-0.005, 0, false)]
    [InlineData(0, 0, false)]
    [InlineData(0.005, 0, true)]
    [InlineData(-0.005, -1, true)]
    [InlineData(0.005, 1, false)]
    public void Collect_FloorCastsShadowOnlyAboveTheSavedSunGroundLevel(double height, double ground, bool casts)
    {
        var view = SectionView(920, [0, 0, 0]);
        var level = new Element { Id = 921, CategoryId = (int)BuiltInCategory.OST_Levels };
        Add(level, BuiltInParameter.LEVEL_ELEV, StorageType.Double, ground);
        var floor = QuadWall(922, [[-3, -2, height], [-1, -2, height], [-1, 2, height], [-3, 2, height]],
            [0, 0, 1], (int)BuiltInCategory.OST_Floors);
        floor.Geometry!.Faces[0].PlaneSurface = true;
        var wall = QuadWall(923, [[-4, -1, -4], [-4, 1, -4], [-4, 1, 0], [-4, -1, 0]], [1, 0, 0]);
        wall.Geometry!.Faces[0].PlaneSurface = true;
        var document = Document(view, level, floor, wall);
        document.RawData.ViewGroundShadows = new Dictionary<int, (double, double, int, int)>
            { [view.Id] = (Math.PI, Math.PI / 4, level.Id, 60) };

        var content = Assert.IsType<ElevationPrinter.ElevationContent>(ElevationPrinter.Collect(document, "east", planeView: view));

        Assert.Equal(casts, content.CastShadows is { Count: > 0 });
    }

    [Theory]
    [InlineData(5.5, false, false)]
    [InlineData(5.5, true, false)]
    [InlineData(5, false, false)]
    [InlineData(4.5, false, false)]
    [InlineData(5.5, false, true)]
    [InlineData(5.5, true, true)]
    [InlineData(4.5, false, true)]
    public void Collect_ClipsAnObliqueWallAtTheActualDepthOfAnOpaqueWall(
        double alignedDepth, bool backFacing, bool section)
    {
        var view = SectionView(927, [0, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        var material = new Element { Id = 928, SerializedMaterialTransparency = 0 };
        var oblique = QuadWall(929, [[-8, -4, 0], [-2, 4, 0], [-2, 4, 4], [-8, -4, 4]],
            backFacing ? [-0.8, 0.6, 0] : [0.8, -0.6, 0]);
        double depth = -alignedDepth;
        var aligned = QuadWall(930, [[depth, -3, 0], [depth, 2, 0], [depth, 2, 4], [depth, -3, 4]], [1, 0, 0]);
        aligned.Geometry!.Faces[0].InnerVertices =
            [[[depth, -2.75, 1], [depth, -2.75, 3], [depth, -2.25, 3], [depth, -2.25, 1]]];
        foreach (var wall in new[] { oblique, aligned })
        {
            var face = Assert.Single(wall.Geometry!.Faces);
            face.PlaneSurface = true;
            face.RenderStyleId = material.Id;
        }
        var document = Document(view, material, oblique, aligned);
        document.RawData.OpaqueViewsWithSurfacePatterns = new HashSet<int> { view.Id };
        if (section) document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        document.RawData.ViewGroundShadows = new Dictionary<int, (double, double, int, int)>
            { [view.Id] = (Math.PI, Math.PI / 4, 1, 60) };

        var content = Assert.IsType<ElevationPrinter.ElevationContent>(
            ElevationPrinter.Collect(document, section ? "section" : "east", planeView: view));
        var (outline, visible) = Assert.Single(content.WallClippedFaces!);

        if (alignedDepth > 5)
        {
            Assert.Equal(-4 * FeetToMillimetres, outline.Min(point => point.X), 6);
            Assert.False(VisibleAt(-2, 2));
            Assert.True(VisibleAt(-2.5, 2));
            Assert.True(VisibleAt(1, 2));
            Assert.True(VisibleAt(-3.5, 2));
        }
        else
        {
            Assert.Equal(-3 * FeetToMillimetres, outline.Min(point => point.X), 6);
            Assert.True(VisibleAt(-2, 2));
            Assert.False(VisibleAt(1, 2));
        }

        bool VisibleAt(double x, double y) =>
            visible.Any(ring => PlanPrinter.PointInPolygon(x * FeetToMillimetres, y * FeetToMillimetres, ring));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Collect_ClipsWallFillAtTheRoofDepthAndKeepsTheRoofOpening(bool transparentRoof, bool slopedCap)
    {
        var view = SectionView(931, [0, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        var material = new Element { Id = 932, SerializedMaterialTransparency = 0 };
        var roofing = new Element { Id = 933, SerializedMaterialTransparency = transparentRoof ? 0.5 : 0 };
        double wallRise = slopedCap ? 0.0625 : 0;
        double wallNormalScale = 1 / Math.Sqrt(1 + wallRise * wallRise);
        var wall = QuadWall(934, [[-5, -3, 0], [-5, 3, 0],
            [-5 - 8 * wallRise, 3, 8], [-5 - 8 * wallRise, -3, 8]],
            [wallNormalScale, 0, wallRise * wallNormalScale]);
        double diagonal = Math.Sqrt(0.5);
        var roof = QuadWall(935, [[-3, -2, 2], [-3, 2, 2], [-9, 2, 8], [-9, -2, 8]],
            [diagonal, 0, diagonal], (int)BuiltInCategory.OST_Roofs);
        var wallFace = Assert.Single(wall.Geometry!.Faces);
        wallFace.PlaneSurface = true;
        wallFace.RenderStyleId = material.Id;
        var roofFace = Assert.Single(roof.Geometry!.Faces);
        roofFace.PlaneSurface = true;
        roofFace.RenderStyleId = roofing.Id;
        roofFace.InnerVertices =
            [[[-3.5, -0.5, 2.5], [-4.5, -0.5, 3.5], [-4.5, 0.5, 3.5], [-3.5, 0.5, 2.5]]];
        var document = Document(view, material, roofing, wall, roof);
        document.RawData.OpaqueViewsWithSurfacePatterns = new HashSet<int> { view.Id };
        document.RawData.ViewGroundShadows = new Dictionary<int, (double, double, int, int)>
            { [view.Id] = (Math.PI, Math.PI / 4, 1, 60) };

        var content = Assert.IsType<ElevationPrinter.ElevationContent>(ElevationPrinter.Collect(document, "east", planeView: view));

        if (transparentRoof)
        {
            Assert.Null(content.WallClippedFaces);
            return;
        }
        var (outline, visible) = Assert.Single(content.WallClippedFaces!);
        Assert.Equal(-3 * FeetToMillimetres, outline.Min(point => point.X), 6);
        Assert.False(VisibleAt(1, 3));
        Assert.True(VisibleAt(0, 3));
        Assert.True(VisibleAt(1, 6));
        Assert.True(VisibleAt(2.5, 3));

        bool VisibleAt(double x, double y) =>
            visible.Any(ring => PlanPrinter.PointInPolygon(x * FeetToMillimetres, y * FeetToMillimetres, ring));
    }

    private static Element SectionView(int id, double[] origin)
    {
        return new Element
        {
            Id = id,
            CategoryId = (int)BuiltInCategory.OST_Views,
            ViewOrigin = origin,
            ViewDirection = [-1, 0, 0],
            ViewHorizontalDirection = [0, 1, 0],
            ViewVerticalDirection = [0, 0, 1],
        };
    }

    [Theory]
    [InlineData(BuiltInCategory.OST_Lines, (int)BuiltInCategory.OST_CurvesWideLines, false, true, true, 70)]
    [InlineData(BuiltInCategory.OST_Lines, (int)BuiltInCategory.OST_CurvesWideLines, false, false, true, 70)]
    [InlineData(BuiltInCategory.OST_Lines, (int)BuiltInCategory.OST_CurvesWideLines, true, true, false, 70)]
    [InlineData(BuiltInCategory.OST_Lines, (int)BuiltInCategory.OST_InvisibleLines, false, true, false, 70)]
    [InlineData(BuiltInCategory.OST_Lines, 0, false, true, true, 0)]
    [InlineData(BuiltInCategory.OST_SketchLines, (int)BuiltInCategory.OST_CurvesWideLines, false, true, true, 0)]
    public void Collect_PrintsADetailLineWithItsOwnStyle(BuiltInCategory category, int styleCategory, bool hidden,
        bool isDetail, bool drawn, int styleId)
    {
        var view = SectionView(900, [0, 0, 0]);
        view.ViewCrop = new ViewCropFrame(0, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -5, -5, 5, 5, true);
        // The line follows the top edge of the wall just behind the view plane.
        var detail = new Element
        {
            Id = 902,
            CategoryId = (int)category,
            SerializedOwnerDbViewId = view.Id,
            Location = new LocationCurve { CurveType = "Line", StartPoint = [0, 0, 2], EndPoint = [0, 3, 2] },
        };
        Add(detail, BuiltInParameter.BUILDING_CURVE_GSTYLE, StorageType.ElementId, 70);
        var wall = QuadWall(901, [[-0.01, 0, 0], [-0.01, 3, 0], [-0.01, 3, 2], [-0.01, 0, 2]], [1, 0, 0]);
        var document = Document(view, wall, detail);
        if (styleCategory != 0)
            document.RawData.GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
            {
                [70] = (styleCategory, -1, 1, 5, 0, -3000010),
            };
        if (hidden)
            document.RawData.ViewHiddenCategories = new Dictionary<int, HashSet<int>> { [view.Id] = [styleCategory] };

        var content = Assert.IsType<ElevationPrinter.ElevationContent>(ElevationPrinter.Collect(
            document, "section", planeView: view, isDetail: isDetail,
            cropWindow: SheetComposer.CropContentRect(view.ViewCrop)));

        var edges = content.Edges.Where(edge => edge.CategoryId == (int)category).ToList();
        Assert.Equal(drawn ? 1 : 0, edges.Count);
        Assert.All(edges, edge => Assert.Equal(styleId, edge.ViewLineStyleId));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(2, false)]
    public void Collect_KeepsDetailLinesWhenTheViewHidesTheModel(int mode, bool drawWall)
    {
        var view = SectionView(900, [0, 0, 0]);
        view.ViewCrop = new ViewCropFrame(0, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -5, -5, 5, 5, true);
        Add(view, BuiltInParameter.VIEW_MODEL_DISPLAY_MODE, StorageType.Integer, mode);
        var wall = QuadWall(901, [[-2, 0, 0], [-2, 3, 0], [-2, 3, 2], [-2, 0, 2]], [1, 0, 0]);
        var detail = new Element
        {
            Id = 902,
            CategoryId = (int)BuiltInCategory.OST_Lines,
            SerializedOwnerDbViewId = view.Id,
            Location = new LocationCurve { CurveType = "Line", StartPoint = [0, 1, 1], EndPoint = [0, 2, 1] },
        };

        var content = Assert.IsType<ElevationPrinter.ElevationContent>(ElevationPrinter.Collect(
            Document(view, wall, detail), "section", planeView: view, isDetail: true,
            cropWindow: SheetComposer.CropContentRect(view.ViewCrop)));

        Assert.Equal(drawWall, content.Faces.Count > 0);
        Assert.Contains(content.Edges, edge => edge.CategoryId == (int)BuiltInCategory.OST_Lines);
        Assert.Equal(drawWall, content.Edges.Any(edge => edge.CategoryId == (int)BuiltInCategory.OST_Walls));
    }

    [Theory]
    [InlineData(true, true, true, false, true)]
    [InlineData(true, true, true, true, true)]
    [InlineData(false, true, true, false, false)]
    [InlineData(true, false, true, false, false)]
    [InlineData(true, true, false, false, false)]
    public void Collect_KeepsPanelOutlineAtItsOwnMullionBoundary(
        bool hiddenLine, bool sameHost, bool atBoundary, bool includeHostSurface, bool panelVisible)
    {
        var view = SectionView(900, [0, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        var panel = QuadWall(901, [[-3, 0, 0], [-3, 3, 0], [-3, 3, 2], [-3, 0, 2]], [1, 0, 0],
            (int)BuiltInCategory.OST_CurtainWallPanels);
        panel.SerializedCurtainHostId = 905;
        double bottom = atBoundary ? 0 : -1;
        var mullion = QuadWall(902, [[-2, 0, bottom], [-2, 3, bottom], [-2, 3, 2], [-2, 0, 2]], [1, 0, 0],
            (int)BuiltInCategory.OST_CurtainWallMullions);
        mullion.SerializedCurtainHostId = sameHost ? 905 : 906;
        Assert.Single(panel.Geometry!.Faces).PlaneSurface = true;
        Assert.Single(mullion.Geometry!.Faces).PlaneSurface = true;
        var host = QuadWall(905, [[-1, -1, -1], [-1, 4, -1], [-1, 4, 3], [-1, -1, 3]], [1, 0, 0]);
        Assert.Single(host.Geometry!.Faces).PlaneSurface = true;
        var document = includeHostSurface ? Document(view, panel, mullion, host) : Document(view, panel, mullion);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        if (hiddenLine) document.RawData.UnshadedHiddenLineViews = new HashSet<int> { view.Id };

        var content = Assert.IsType<ElevationPrinter.ElevationContent>(ElevationPrinter.Collect(document, "section",
            planeView: view));

        var bottomEdges = content.Edges.Where(edge => Math.Abs(edge.Y1) < 1e-6 && Math.Abs(edge.Y2) < 1e-6);
        Assert.Equal(panelVisible, bottomEdges.Any(edge => edge.CategoryId == (int)BuiltInCategory.OST_CurtainWallPanels));
        if (atBoundary)
            Assert.Single(bottomEdges, edge => edge.CategoryId == (int)BuiltInCategory.OST_CurtainWallMullions);
    }

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void DrawSectionDimensions_UsesProjectedWitnessesAndSavedEqualityText(bool hidden)
    {
        var font = PdfFonts.TryFind(out _) ?? throw new SkipException("No TrueType font was found on this machine.");
        var view = SectionView(900, [4, 0, 0]);
        view.ViewAnnotationCropActive = false;
        var dimension = new RevitFileInfo.PlanDimension(901, 902, [4, 20, 30], [0, 0.6, 0.8],
            [[4, 19.2, 30.6], [4, 25.2, 38.6], [4, 31.2, 46.6]], [10, 10]) { EqualityText = "SAME" };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [view],
            PlanDimensions = new Dictionary<int, List<RevitFileInfo.PlanDimension>> { [view.Id] = [dimension] },
            PlanDimensionStyles = new Dictionary<int, RevitFileInfo.PlanDimensionStyle>
                { [902] = new(0.01, 60, 61, 0, 0.001, 0, 0.001, 0.002) },
            ViewHiddenElements = new Dictionary<int, HashSet<int>> { [view.Id] = hidden ? [901] : [] },
        });
        var crop = new ViewCropFrame(4, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], 0, 0, 100, 100, true);
        var page = new PdfDocument { Font = font }.AddPage(PdfPageSize.A3);

        PlanPrinter.DrawSectionDimensions(page, document, view, crop, FeetToMillimetres, 0, 0, 0, 0);

        if (hidden)
        {
            Assert.Empty(page.Content);
            return;
        }
        var expected = new PdfDocument { Font = font }.AddPage(PdfPageSize.A3);
        expected.DrawLine(20, 30, 32, 46, 0.1);
        Assert.StartsWith(expected.Content, page.Content);
        var glyphs = string.Concat("SAME".Select(character => font.GlyphOf(character).ToString("X4")));
        Assert.Equal(2, page.Content.Split($"<{glyphs}> Tj").Length - 1);
    }

    [Theory]
    [InlineData(20)]
    // Arrows that would meet are moved out by Revit; such a dimension is left out.
    [InlineData(6)]
    public void DrawSectionDimensions_DrawsOpenArrowsAndWitnessLinesAcrossTheLine(double length)
    {
        var view = SectionView(900, [4, 0, 0]);
        view.ViewAnnotationCropActive = false;
        // The first element stands 2 ft off the dimension line, the second only half a foot, within the 1 mm gap.
        var dimension = new RevitFileInfo.PlanDimension(901, 902, [0, 10, 0], [1, 0, 0],
            [[0, 12, 0], [length, 10.5, 0]], [length]) { EqualityText = "EQ" };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [view],
            PlanDimensions = new Dictionary<int, List<RevitFileInfo.PlanDimension>> { [view.Id] = [dimension] },
            PlanDimensionStyles = new Dictionary<int, RevitFileInfo.PlanDimensionStyle>
            {
                [902] = new(0.01, 60, 61, 0, 3 / FeetToMillimetres, 1 / FeetToMillimetres, 0.001, 2 / FeetToMillimetres)
                    { ArrowAngle = 2 * Math.Atan(0.25), },
            },
        });
        var crop = new ViewCropFrame(0, 0, 0, [1, 0, 0], [0, 1, 0], [0, 0, 1], 0, 0, 100, 100, true);
        var page = new PdfDocument().AddPage(PdfPageSize.A3);

        PlanPrinter.DrawSectionDimensions(page, document, view, crop, FeetToMillimetres, 0, 0, 0, 0);

        if (length < 8)
        {
            Assert.Empty(page.Content);
            return;
        }
        var expected = new PdfDocument().AddPage(PdfPageSize.A3);
        expected.DrawLine(0, 10, 20, 10, 0.1);
        expected.DrawLine(0, 10, 2, 10.5, 0.5);
        expected.DrawLine(0, 10, 2, 9.5, 0.5);
        expected.DrawLine(20, 10, 18, 10.5, 0.5);
        expected.DrawLine(20, 10, 18, 9.5, 0.5);
        expected.DrawLine(0, 10, 0, 11, 0.1);
        expected.DrawLine(0, 10, 0, 7, 0.1);
        expected.DrawLine(20, 10, 20, 9.5, 0.1);
        expected.DrawLine(20, 10, 20, 13, 0.1);
        Assert.Equal(expected.Content, page.Content);
    }

    [Theory]
    [InlineData(true, true, true, true)]
    [InlineData(false, true, false, true)]
    [InlineData(null, true, false, false)]
    [InlineData(true, false, true, false)]
    public void DrawContent_UsesSeparateSolidMaterialInksForProjectedFacesAndClosedCuts(
        bool? showSurfacePatterns, bool closed, bool surfaceInk, bool cutInk)
    {
        const int material = 50, pattern = 51;
        var view = SectionView(900, [10, 0, 0]);
        var projection = QuadWall(901, [[7, 2, 0], [7, 4, 0], [7, 4, 3], [7, 2, 3]], [1, 0, 0],
            (int)BuiltInCategory.OST_StructuralFraming);
        projection.Geometry!.Faces[0].PlaneSurface = true;
        var section = new Element
        {
            Id = 902, CategoryId = (int)BuiltInCategory.OST_StructuralColumns,
            Geometry = ZoneBox(0, 3, 0, 1),
        };
        if (!closed) section.Geometry.Faces.RemoveAt(0);
        foreach (var face in projection.Geometry.Faces.Concat(section.Geometry.Faces))
            face.RenderStyleId = material;
        var document = Document(view, projection, section);
        if (showSurfacePatterns is bool show)
            document.RawData.SectionMaterialPatternViews = new Dictionary<int, bool> { [view.Id] = show };
        document.RawData.FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
            { [pattern] = ("Solid", []) };
        document.RawData.MaterialPatterns = new Dictionary<int, (int, int, int?)>
            { [material] = (pattern, pattern, 0x0000ff) };
        document.RawData.MaterialCutPatternColors = new Dictionary<int, int> { [material] = 0xff0000 };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;
        var page = new PdfDocument().AddPage(PdfPageSize.A4);
        ElevationPrinter.DrawContent(page, content, 100, 10, 10);

        Assert.Equal(surfaceInk, page.Content.Contains("1 0 0 rg"));
        Assert.Equal(cutInk, page.Content.Contains("0 0 1 rg"));
        if (cutInk)
        {
            var cut = Assert.Single(content.SolidCuts!);
            Assert.Equal(4, Assert.Single(cut.Rings).Count);
        }
    }

    [Theory]
    [InlineData(1, 3, true)]
    [InlineData(2, 3, false)]
    [InlineData(3, 3, false)]
    [InlineData(1, -1, false)]
    [InlineData(1, 4, false)] // pattern 4 draws lines, not a solid
    public void DrawContent_FillsAWallCutInACoarseViewWithTheCoarseFillOfItsType(
        int detailLevel, int coarsePattern, bool filled)
    {
        const int typeId = 105, solid = 3, lines = 4;
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, detailLevel);
        var type = new Element { Id = typeId, SerializedHostTypeFields = new(coarsePattern, 0x0000ff, null, null, null) };
        var wall = new Element
        {
            Id = 901, TypeId = typeId, CategoryId = (int)BuiltInCategory.OST_Walls,
            Geometry = ZoneBox(0, 3, 0, 1),
        };
        var document = Document(view, wall, type);
        document.RawData.FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
        {
            [solid] = ("Solid", []),
            [lines] = ("Lines", [new(0, 0, 0, 0, 0.01, [0.01, 0.02], Target: 0)]),
        };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;
        var page = new PdfDocument().AddPage(PdfPageSize.A4);
        ElevationPrinter.DrawContent(page, content, 100, 10, 10);

        Assert.Equal(filled, page.Content.Contains("1 0 0 rg"));
        Assert.Equal(filled, content.SolidCuts is { Count: 1 });
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    public void Collect_DrawsRebarThePlainWayOnlyInACoarseView(int detailLevel, bool coarse)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, detailLevel);
        var wall = QuadWall(901, [[7, 2, 0], [7, 4, 0], [7, 4, 3], [7, 2, 3]], [1, 0, 0]);
        var document = Document(view, wall);

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        Assert.Equal(coarse, content.CoarseReinforcement);
    }

    [Theory]
    [InlineData("section", true, true)]
    [InlineData("south", true, true)]
    [InlineData("south", false, false)]
    public void DrawContent_PrintsTheSolidPatternOfAStructuralColumnInAnElevationLikeInASection(
        string direction, bool listed, bool surfaceInk)
    {
        const int material = 50, pattern = 51;
        var view = SectionView(900, [10, 0, 0]);
        var column = QuadWall(901, [[7, 2, 0], [7, 4, 0], [7, 4, 3], [7, 2, 3]], [1, 0, 0],
            (int)BuiltInCategory.OST_StructuralColumns);
        column.Geometry!.Faces[0].PlaneSurface = true;
        column.Geometry.Faces[0].RenderStyleId = material;
        var document = Document(view, column);
        if (listed) document.RawData.SectionMaterialPatternViews = new Dictionary<int, bool> { [view.Id] = true };
        document.RawData.FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
            { [pattern] = ("Solid", []) };
        document.RawData.MaterialPatterns = new Dictionary<int, (int, int, int?)>
            { [material] = (pattern, pattern, 0x0000ff) };

        var content = ElevationPrinter.Collect(document, direction, planeView: view)!;
        var page = new PdfDocument().AddPage(PdfPageSize.A4);
        ElevationPrinter.DrawContent(page, content, 100, 10, 10);

        Assert.Equal(surfaceInk, page.Content.Contains("1 0 0 rg"));
    }

    [Theory]
    [InlineData(true, true, 0, true)]
    [InlineData(false, true, 0, false)]
    [InlineData(true, false, 0, false)]
    [InlineData(true, true, 0.5, false)]
    public void DrawContent_FillsAProjectedFaceOfAConsistentColorsSectionWithTheMaterialColor(
        bool consistentColors, bool towardViewer, double transparency, bool materialInk)
    {
        const int materialId = 50;
        var view = SectionView(900, [10, 0, 0]);
        var wall = QuadWall(901, [[7, 2, 0], [7, 4, 0], [7, 4, 3], [7, 2, 3]], [towardViewer ? 1 : -1, 0, 0]);
        wall.Geometry!.Faces[0].PlaneSurface = true;
        wall.Geometry.Faces[0].RenderStyleId = materialId;
        var material = new Element { Id = materialId, SerializedMaterialTransparency = transparency };
        Add(material, BuiltInParameter.MATERIAL_PARAM_COLOR, StorageType.Integer, 0x0000ff);
        var document = Document(view, wall, material);
        document.RawData.SectionMaterialPatternViews = new Dictionary<int, bool> { [view.Id] = false };
        if (consistentColors) document.RawData.ConsistentColorSectionViews = new HashSet<int> { view.Id };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;
        var page = new PdfDocument().AddPage(PdfPageSize.A4);
        ElevationPrinter.DrawContent(page, content, 100, 10, 10);

        Assert.Equal(materialInk, page.Content.Contains("1 0 0 rg"));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Collect_DropsTheJoinOfACurvedFacetOnlyInAConsistentColorsSection(bool consistentColors, bool jointInked)
    {
        var view = SectionView(900, [10, 0, 0]);
        // A flat face and the first facet of a round that turns 15 degrees away from it, both toward the viewer.
        var plate = QuadWall(901, [[7, 0, 0], [7, 2, 0], [7, 2, 3], [7, 0, 3]], [1, 0, 0]);
        plate.Geometry!.Faces[0].PlaneSurface = true;
        double step = Math.Tan(15 * Math.PI / 180);
        var round = QuadWall(902, [[7, 2, 0], [7 - step, 3, 0], [7 - step, 3, 3], [7, 2, 3]],
            [Math.Cos(15 * Math.PI / 180), Math.Sin(15 * Math.PI / 180), 0]);
        var document = Document(view, plate, round);
        document.RawData.SectionMaterialPatternViews = new Dictionary<int, bool> { [view.Id] = false };
        if (consistentColors) document.RawData.ConsistentColorSectionViews = new HashSet<int> { view.Id };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        Assert.Equal(jointInked, content.Edges.Any(edge => !edge.IsCut
            && Math.Abs(edge.X1 - 2 * FeetToMillimetres) < 1e-6 && Math.Abs(edge.X2 - 2 * FeetToMillimetres) < 1e-6));
        // The outer sides of both faces stay inked.
        Assert.Contains(content.Edges, edge => Math.Abs(edge.X1) < 1e-6 && Math.Abs(edge.X2) < 1e-6);
        Assert.Contains(content.Edges, edge => Math.Abs(edge.X1 - 3 * FeetToMillimetres) < 1e-6
            && Math.Abs(edge.X2 - 3 * FeetToMillimetres) < 1e-6);
    }

    [Theory]
    [InlineData(true, 0, 15, false)]
    // Another visual style inks every edge of the flat face.
    [InlineData(false, 0, 15, true)]
    // A fold of 45 degrees is a crease, not the step of a round.
    [InlineData(true, 0, 45, true)]
    // A facet that turns away from the viewer is the silhouette of the round, however small the step.
    [InlineData(true, 59.5, 91, true)]
    [InlineData(false, 59.5, 91, true)]
    public void Collect_DropsTheJoinOfAFlatFaceAndACurvedFacetThatTheDrawingLeavesOut(
        bool consistentColors, double plateDegrees, double facetDegrees, bool jointInked)
    {
        var view = SectionView(900, [10, 0, 0]);
        // The angles are measured from the direction to the viewer, toward the next face.
        double plateAngle = plateDegrees * Math.PI / 180, facetAngle = facetDegrees * Math.PI / 180;
        var plate = QuadWall(901, [[7, 0, 0], [7, 2, 0], [7, 2, 3], [7, 0, 3]],
            [Math.Cos(plateAngle), Math.Sin(plateAngle), 0]);
        plate.Geometry!.Faces[0].PlaneSurface = true;
        // The first facet of a round with no analytic surface: it is not drawn, but it still meets the flat face.
        var round = QuadWall(902, [[7, 2, 0], [7, 3, 0], [7, 3, 3], [7, 2, 3]],
            [Math.Cos(facetAngle), Math.Sin(facetAngle), 0]);
        round.Geometry!.Faces[0].CurvedSurface = true;
        var document = Document(view, plate, round);
        document.RawData.SectionMaterialPatternViews = new Dictionary<int, bool> { [view.Id] = false };
        if (consistentColors) document.RawData.ConsistentColorSectionViews = new HashSet<int> { view.Id };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        Assert.Equal(jointInked, content.Edges.Any(edge => !edge.IsCut
            && Math.Abs(edge.X1 - 2 * FeetToMillimetres) < 1e-6 && Math.Abs(edge.X2 - 2 * FeetToMillimetres) < 1e-6));
        // The outer sides of the flat face stay inked.
        Assert.Contains(content.Edges, edge => Math.Abs(edge.X1) < 1e-6 && Math.Abs(edge.X2) < 1e-6);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Collect_InksTheSilhouetteOfANarrowRoundBesideAFlatFace(bool consistentColors)
    {
        var view = SectionView(900, [10, 0, 0]);
        // A flat face, a facet of a round that is a sliver in the view (under 2 mm wide) and the next facet, edge-on.
        double turn = 15 * Math.PI / 180, far = 7 - 0.006 * Math.Tan(turn);
        var member = QuadWall(901, [[7, 0, 0], [7, 2, 0], [7, 2, 3], [7, 0, 3]], [1, 0, 0],
            (int)BuiltInCategory.OST_StructuralFraming);
        member.Geometry!.Faces[0].PlaneSurface = true;
        foreach (var facet in new[]
        {
            QuadWall(0, [[7, 2, 0], [far, 2.006, 0], [far, 2.006, 3], [7, 2, 3]], [Math.Cos(turn), Math.Sin(turn), 0]),
            QuadWall(0, [[far, 2.006, 0], [6.9, 2.006, 0], [6.9, 2.006, 3], [far, 2.006, 3]], [0, 1, 0]),
        })
        {
            var face = facet.Geometry!.Faces[0];
            face.GeometryNode = 11;
            face.MeshMarker = 1;
            member.Geometry.Faces.Add(face);
        }
        member.Geometry.MeshNodes = [new GeometryNode(11, 0,
            [new BrFace { Marker = 1, SurfaceKind = SurfaceKind.Cylinder, Loops = [] }], 1)];
        var document = Document(view, member);
        document.RawData.SectionMaterialPatternViews = new Dictionary<int, bool> { [view.Id] = false };
        if (consistentColors) document.RawData.ConsistentColorSectionViews = new HashSet<int> { view.Id };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        bool InkedAt(double y) => content.Edges.Any(edge => !edge.IsCut
            && Math.Abs(edge.X1 - y * FeetToMillimetres) < 1e-6 && Math.Abs(edge.X2 - y * FeetToMillimetres) < 1e-6);
        // Consistent colours move the line from the join of the flat face to the silhouette of the round.
        Assert.Equal(consistentColors, InkedAt(2.006));
        Assert.Equal(!consistentColors, InkedAt(2));
    }

    [Theory]
    // A section inks the projected edges of every category with that category's pen, in any visual style.
    [InlineData(0.82, "0.26 w")]
    // An elevation inks them the same way, as the reference does for a structural elevation.
    [InlineData(1.0, "0.26 w")]
    // A category with no style of its own inks with the pen of the walls.
    [InlineData(1.0, "0.54 w", (int)BuiltInCategory.OST_Furniture)]
    public void DrawContent_InksProjectedEdgesWithTheirCategoryPen(double faceFill,
        string width, int category = (int)BuiltInCategory.OST_StructuralFraming)
    {
        int walls = (int)BuiltInCategory.OST_Walls, framing = (int)BuiltInCategory.OST_StructuralFraming;
        var edge = new ElevationPrinter.CollectedEdge(0, 300, 1000, 300, 100, 100, 0, -1, 0, 0, 0, 0, CategoryId: category);
        var content = new ElevationPrinter.ElevationContent([], [], [], [], [edge], 0, 0, 1000, 600);
        var document = Document();
        document.RawData.GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
        {
            [1] = (walls, -1, 1, 1, 0, 0),
            [2] = (framing, -1, 1, 3, 0, 0),
        };
        document.RawData.PenWidthTable = (new Dictionary<int, double[]>
        {
            [100] = [0.54 / 864, 1.0 / 864, 0.26 / 864],
        }, []);
        var page = new PdfDocument().AddPage(PdfPageSize.A1.Landscape);

        ElevationPrinter.DrawContent(page, content, 100, 0, 0, faceFill, document: document, clipRect: (0, 0, 1000, 600));

        Assert.Contains(width, page.Content);
    }

    [Theory]
    [InlineData(11, true)]
    [InlineData(9, true)]
    [InlineData(9.8, false)]
    public void Collect_CroppedDetailHatchesAClosedBeamCutWhoseCurvedPatchLiesOffThePlane(double patchX, bool hatched)
    {
        const int material = 102, pattern = 103;
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, 3);
        var crop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -3, -3, 3, 3, true);
        view.ViewCrop = crop;
        var beam = new Element
        {
            Id = 901, TypeId = 105, CategoryId = (int)BuiltInCategory.OST_StructuralFraming,
            Geometry = ZoneBox(-1, 0, -2, 2), BoundingBox = [8, -2, -1, 12, 2, 0],
        };
        // A rounded corner patch 0.2 ft deep: wholly in front of or behind the plane, or straddling it.
        beam.Geometry!.Faces.Add(new GeoFace
        {
            CurvedSurface = true, Normal = [1, 0, 0],
            OuterVertices = [[patchX, 1, -1], [patchX + 0.2, 1, -1], [patchX + 0.2, 2, 0], [patchX, 2, 0]],
        });
        foreach (var face in beam.Geometry.Faces) face.NestedRenderStyleId = material;
        var document = Document(view, beam, new Element { Id = 105 });
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        document.RawData.FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
            { [pattern] = ("Test", [new(0, 0, 0, 0, 0.01, [0.01, 0.02], Target: 0)]) };
        document.RawData.MaterialPatterns = new Dictionary<int, (int, int, int?)> { [material] = (pattern, -1, null) };

        var content = ElevationPrinter.Collect(document, "section", planeView: view, isDetail: true,
            cropWindow: SheetComposer.CropContentRect(crop), viewportScale: 10)!;

        Assert.Equal(hatched, content.LayerHatches is { Count: 1 });
    }

    [Theory]
    [InlineData(BuiltInCategory.OST_Floors, true, 2, false)]
    [InlineData(BuiltInCategory.OST_EdgeSlab, true, 2, false)]
    [InlineData(BuiltInCategory.OST_StructuralFraming, true, 2, false)]
    [InlineData(BuiltInCategory.OST_Floors, false, 2, false)]
    [InlineData(BuiltInCategory.OST_EdgeSlab, false, 2, false)]
    [InlineData(BuiltInCategory.OST_StructuralFraming, false, 2, false)]
    [InlineData(BuiltInCategory.OST_StructuralFoundation, true, 2, false)]
    [InlineData(BuiltInCategory.OST_StructuralFoundation, false, 2, false)]
    [InlineData(BuiltInCategory.OST_Floors, true, 1, true)]
    [InlineData(BuiltInCategory.OST_Floors, true, 3, true)]
    // A Coarse view keeps the material of a footing, but not of a foundation slab built of layers.
    [InlineData(BuiltInCategory.OST_StructuralFoundation, true, 1, false)]
    [InlineData(BuiltInCategory.OST_StructuralFoundation, true, 1, false, true)]
    // The wall of an engineering section fades its pattern too.
    [InlineData(BuiltInCategory.OST_Walls, true, 3, true, true)]
    [InlineData(BuiltInCategory.OST_Walls, true, 3, false, true)]
    public void Collect_CroppedDetailPrintsTheMaterialOfAClosedConcreteCut(
        BuiltInCategory category, bool closed, int detailLevel, bool engineering, bool layered = false)
    {
        const int material = 102, pattern = 103;
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, detailLevel);
        if (engineering) Add(view, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, 4);
        var crop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -3, -3, 3, 3, true);
        view.ViewCrop = crop;
        var type = new Element { Id = 105 };
        if (category == BuiltInCategory.OST_Floors || layered)
            type.SerializedHostTypeLayers = [new(BitConverter.DoubleToInt64Bits(1), 1, -1, material, -1, 0, 1)];
        var host = new Element
        {
            Id = 901, TypeId = type.Id, CategoryId = (int)category,
            Geometry = ZoneBox(-1, 0, -2, 2), BoundingBox = [8, -2, -1, 12, 2, 0],
        };
        foreach (var face in host.Geometry.Faces)
        {
            if (category == BuiltInCategory.OST_StructuralFraming) face.NestedRenderStyleId = material;
            else face.RenderStyleId = material;
        }
        if (!closed) host.Geometry.Faces.RemoveAt(2);
        var document = Document(view, host, type);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        if (engineering) document.RawData.UnshadedHiddenLineViews = new HashSet<int> { view.Id };
        document.RawData.FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
            { [pattern] = ("Test", [new(0, 0, 0, 0, 0.01, [0.01, 0.02], Target: 0)]) };
        document.RawData.MaterialPatterns = new Dictionary<int, (int, int, int?)>
            { [material] = (pattern, -1, null) };
        document.RawData.MaterialCutPatternColors = new Dictionary<int, int> { [material] = 0x0000ff };

        var content = ElevationPrinter.Collect(document, "section", planeView: view, isDetail: true,
            cropWindow: SheetComposer.CropContentRect(crop), viewportScale: 10)!;
        if (!closed || detailLevel == 1 && (category != BuiltInCategory.OST_StructuralFoundation || layered))
        {
            Assert.Empty(content.LayerHatches ?? []);
            return;
        }

        var hatch = Assert.Single(content.LayerHatches!);
        Assert.Equal(4, hatch.Polygon.Count);
        Assert.Equal(engineering ? new PdfColor(1, 2d / 3, 2d / 3) : new PdfColor(1, 0, 0), hatch.Color);
        Assert.Same(document.RawData.FillPatterns[pattern].Grids, hatch.Grids);
    }

    [Theory]
    [InlineData(true, 10, true, false, false)]
    [InlineData(true, 10, true, true, false)]
    [InlineData(false, 10, false, false, false)]
    [InlineData(true, 6.5, false, false, false)]
    [InlineData(true, 10, true, false, true)]
    [InlineData(true, 10, true, true, true)]
    [InlineData(false, 10, false, false, true)]
    [InlineData(true, 6.5, false, false, true)]
    public void Collect_ProjectsClosedSectionMeshWithoutItsFacetSeams(
        bool closed, double planeX, bool projected, bool covered, bool fineEquipment)
    {
        var view = SectionView(1, [planeX, 0, 0]);
        if (fineEquipment)
        {
            Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 50);
            view.ViewCrop = new ViewCropFrame(planeX, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -3, -3, 5, 5, true);
        }
        var model = QuadWall(2, [[7, 0, 0], [7, 2, 0], [7, 2, 1], [7, 0, 1]], [1, 0, 0],
            (int)(fineEquipment ? BuiltInCategory.OST_SpecialityEquipment : BuiltInCategory.OST_GenericModel));
        if (fineEquipment)
        {
            model.NativeRootClassName = "FamilyInstance";
            model.NativeRootClassChain = ["FamilyInstance"];
        }
        var geometry = model.Geometry!;
        geometry.Faces[0].GeometryNode = 11;
        geometry.Faces[0].MeshMarker = 1;
        geometry.Faces.AddRange([
            new() { OuterVertices = [[7, 0, 1], [7, 2, 1], [7, 2, 2], [7, 0, 2]], Normal = [1, 0, 0], GeometryNode = 11, MeshMarker = 1 },
            new() { OuterVertices = [[6, 0, 0], [6, 0, 2], [6, 2, 2], [6, 2, 0]], Normal = [-1, 0, 0], PlaneSurface = true },
            new() { OuterVertices = [[6, 0, 0], [7, 0, 0], [7, 0, 2], [6, 0, 2]], Normal = [0, -1, 0], PlaneSurface = true },
            new() { OuterVertices = [[6, 2, 0], [6, 2, 2], [7, 2, 2], [7, 2, 0]], Normal = [0, 1, 0], PlaneSurface = true },
            new() { OuterVertices = [[6, 0, 0], [6, 2, 0], [7, 2, 0], [7, 0, 0]], Normal = [0, 0, -1], PlaneSurface = true },
            new() { OuterVertices = [[6, 0, 2], [7, 0, 2], [7, 2, 2], [6, 2, 2]], Normal = [0, 0, 1], PlaneSurface = true },
        ]);
        int bodyFaceCount = geometry.Faces.Count;
        geometry.Faces.AddRange(geometry.Faces.Take(bodyFaceCount).Select(face => new GeoFace
        {
            OuterVertices = face.OuterVertices!.Select(point => new[] { point[0] - 2, point[1], point[2] }).ToList(),
            Normal = face.Normal, PlaneSurface = true,
        }).ToArray());
        geometry.BrepSolids = [
            new() { IsClosed = closed, FaceIndices = Enumerable.Range(0, bodyFaceCount).ToList() },
            new() { IsClosed = true, FaceIndices = Enumerable.Range(bodyFaceCount, bodyFaceCount).ToList() },
        ];
        geometry.MeshNodes = [new GeometryNode(11, 0, [new BrFace { Marker = 1, SurfaceKind = SurfaceKind.Revolved, Loops = [] }], 3)];
        if (fineEquipment)
        {
            var second = geometry.Faces[bodyFaceCount];
            second.GeometryNode = 12;
            second.MeshMarker = 2;
            second.PlaneSurface = false;
            geometry.MeshNodes.Add(new GeometryNode(12, 0,
                [new BrFace { Marker = 2, SurfaceKind = SurfaceKind.Revolved, Loops = [] }], 3));
            geometry.Faces.Add(new GeoFace
            {
                OuterVertices = [[6, 0, 0], [7, 0, 1], [6, 0, 2]], Normal = [0, 1, 0],
            });
        }
        var document = covered
            ? Document(view, model, QuadWall(3, [[8, -1, -1], [8, 3, -1], [8, 3, 3], [8, -1, 3]], [1, 0, 0]))
            : Document(view, model);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        var edges = content.Edges.Where(edge => edge.CategoryId == model.CategoryId).ToList();
        Assert.Equal(projected && !covered, edges.Any(edge => edge.SilhouetteOwnerId == model.Id));
        if (!projected) return;
        if (covered)
        {
            Assert.Empty(edges);
            return;
        }
        Assert.Contains(edges, edge => edge.Y1 == 0 && edge.Y2 == 0);
        Assert.Contains(edges, edge => edge.Y1 == 2 * FeetToMillimetres && edge.Y2 == edge.Y1);
        Assert.DoesNotContain(edges, edge => edge.Y1 == FeetToMillimetres && edge.Y2 == edge.Y1);
    }

    [Theory]
    [InlineData(true, 20)]
    [InlineData(false, 20)]
    [InlineData(true, 100)]
    [InlineData(false, 100)]
    [InlineData(true, 100, "east", true, true)]
    [InlineData(false, 100, "east", true, true)]
    [InlineData(true, 100, "east", true, false)]
    [InlineData(true, 100, "east", false, true)]
    [InlineData(true, 100, "east", true, true, true)]
    [InlineData(true, 100, "east", true, true, true, false, false, false, true)]
    [InlineData(true, 100, "east", true, true, false, false, false, false, true)]
    [InlineData(true, 100, "east", false, true, false, false, false, false, false, true)]
    [InlineData(false, 100, "east", false, true)]
    [InlineData(true, 100, "east", false, true, true)]
    [InlineData(true, 100, "east", false, true, false, true)]
    [InlineData(true, 100, "east", false, true, false, false, true)]
    [InlineData(true, 100, "east", true, true, false, false, true)]
    [InlineData(true, 100, "east", false, true, false, false, false, true)]
    [InlineData(true, 20, "section", false, false, false, false, false, false, false, false, true)]
    [InlineData(true, 100, "east", false, true, false, false, false, false, false, false, true)]
    public void Collect_ProjectsThinRoundRailWithItsVerifiedPlacedFaces(bool matchingFaces, int scale,
        string direction = "section", bool inclined = false, bool surfacePatterns = false, bool occluded = false,
        bool rotate = false, bool rotateAboutZ = false, bool generalPlacement = false, bool glazedCover = false,
        bool facingFacetNormals = false, bool hidden = false)
    {
        const double radius = 1d / 192;
        double rise = inclined ? 0.25 : 0;
        double run = Math.Sqrt(1 - rise * rise);
        // The general case slants the rail along all three axes so that every term of the placement matrix reaches the
        // printed endpoints.
        double[] axis = generalPlacement ? [2d / 11, 6d / 11, 9d / 11] : [0, run, rise];
        double[] ringX = generalPlacement ? [6 / Math.Sqrt(40), -2 / Math.Sqrt(40), 0] : [1, 0, 0];
        double[] ringY =
        [
            ringX[1] * axis[2] - ringX[2] * axis[1], ringX[2] * axis[0] - ringX[0] * axis[2],
            ringX[0] * axis[1] - ringX[1] * axis[0],
        ];
        var view = SectionView(1, [10, 0, 2]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, scale);
        var symbol = new Element { Id = 3, NativeRecordClass = 492, Geometry = new GeometryData() };
        double c = rotate || rotateAboutZ ? 0.8 : 1, s = rotate || rotateAboutZ ? 0.6 : 0;
        // The rows are the placement matrix; the origin is non-zero when the rail turns about Z so a dropped or
        // transposed origin and a transposed matrix each move the printed endpoints. The general rotation has nine
        // distinct non-zero terms (a unit quaternion turned into integers over 57), so a mixed row or a transposed
        // matrix cannot land on the same endpoints.
        double[] transform = generalPlacement
            ? [47d / 57, -32d / 57, -4d / 57, -16d / 57, -17d / 57, -52d / 57, 28d / 57, 44d / 57, -23d / 57, 0.5, 0.25, 0.75]
            : rotateAboutZ ? [c, -s, 0, s, c, 0, 0, 0, 1, 0.5, 0.25, 0.75] : [1, 0, 0, 0, c, -s, 0, s, c, 0, 0, 0];
        double[] Place(double[] point) =>
        [
            transform[9] + transform[0] * point[0] + transform[1] * point[1] + transform[2] * point[2],
            transform[10] + transform[3] * point[0] + transform[4] * point[1] + transform[5] * point[2],
            transform[11] + transform[6] * point[0] + transform[7] * point[1] + transform[8] * point[2],
        ];
        var rail = new Element
        {
            Id = 2, CategoryId = (int)BuiltInCategory.OST_StairsRailing, SerializedBaseRailingSymbolId = symbol.Id,
            Geometry = new GeometryData
            {
                Instances = [new GeoInstance { SymbolId = symbol.Id, Transform = transform }],
            },
        };
        for (int facet = 0; facet < 32; facet++)
        {
            double[] Point(int index, double distance)
            {
                double angle = index * Math.PI / 16;
                double along = radius * Math.Cos(angle), across = radius * Math.Sin(angle);
                return
                [
                    9 + distance * axis[0] + along * ringX[0] + across * ringY[0],
                    distance * axis[1] + along * ringX[1] + across * ringY[1],
                    2 + distance * axis[2] + along * ringX[2] + across * ringY[2],
                ];
            }
            List<double[]> ring = [Point(facet, 0), Point(facet + 1, 0), Point(facet + 1, 11), Point(facet, 11)];
            uint face = facet < 16 ? 10u : 11u;
            symbol.Geometry.Faces.Add(new GeoFace
            {
                CurvedSurface = true, AnalyticCylinderOrigin = [9, 0, 2], AnalyticCylinderAxis = axis,
                AnalyticCylinderRadius = radius, SourceFace = face, OuterVertices = ring,
            });
            rail.Geometry.Faces.Add(new GeoFace
            {
                MeshMarker = !matchingFaces && facet == 0 ? 0 : face,
                GInfoFlags = hidden ? 0x000882E4u : null,
                OuterVertices = ring.Select(Place).ToList(),
                Normal = facingFacetNormals
                    ? [Math.Cos((facet + 0.5) * Math.PI / 16), 0, -Math.Sin((facet + 0.5) * Math.PI / 16)]
                    : [1, 0, 0],
            });
        }

        bool elevation = direction == "east";
        // A rail turned about Z crosses the plane the usual wall stands in, so that wall is moved behind the whole rail.
        double wallDepth = occluded ? 9.5 : generalPlacement ? 4 : rotateAboutZ ? -2 : 8;
        var wall = QuadWall(4, [[wallDepth, -1, 0], [wallDepth, 12, 0], [wallDepth, 12, 7], [wallDepth, -1, 7]],
            [1, 0, 0], (int)(glazedCover ? BuiltInCategory.OST_CurtainWallPanels : BuiltInCategory.OST_Walls));
        RvtDocument document;
        if (glazedCover)
        {
            var glass = new Element { Id = 5, SerializedMaterialTransparency = 0.9 };
            var face = Assert.Single(wall.Geometry!.Faces);
            face.PlaneSurface = true;
            face.RenderStyleId = glass.Id;
            document = Document(rail, symbol, wall, glass);
        }
        else document = elevation ? Document(rail, symbol, wall) : Document(rail, symbol);
        if (surfacePatterns) document.RawData.OpaqueViewsWithSurfacePatterns = new HashSet<int> { view.Id };
        var content = ElevationPrinter.Collect(document, direction, planeView: view, isDetail: scale == 20);
        if (elevation)
        {
            Assert.NotNull(content);
            Assert.Single(content.Faces);
            var tubes = content.Edges.Where(edge => edge.CategoryId == rail.CategoryId
                && Math.Abs(edge.X2 - edge.X1) > 2500).ToList();
            if (!matchingFaces || !surfacePatterns || occluded || hidden)
                Assert.Empty(tubes);
            else
            {
                var side = Assert.Single(tubes);
                double[] start = Place([9, 0, 2]), end = Place([9 + 11 * axis[0], 11 * axis[1], 2 + 11 * axis[2]]);
                Assert.Equal(start[1] * FeetToMillimetres, side.X1, 6);
                Assert.Equal(start[2] * FeetToMillimetres, side.Y1, 6);
                Assert.Equal(end[1] * FeetToMillimetres, side.X2, 6);
                Assert.Equal(end[2] * FeetToMillimetres, side.Y2, 6);
            }
            return;
        }

        if (!matchingFaces || hidden)
        {
            Assert.Null(content);
            return;
        }
        Assert.NotNull(content);
        var projection = Assert.Single(content.Faces);
        Assert.Equal((2 - radius) * FeetToMillimetres, projection.Points.Min(point => point.Y), 6);
        Assert.Equal((2 + radius) * FeetToMillimetres, projection.Points.Max(point => point.Y), 6);
        var sides = content.Edges.Where(edge => Math.Abs(edge.X2 - edge.X1) > 3000).ToList();
        Assert.Equal(scale == 20 ? 2 : 1, sides.Count);
    }

    [Theory]
    [InlineData(50, true, false, false, false)]
    [InlineData(50, true, true, false, false)]
    [InlineData(50, false, false, false, false)]
    [InlineData(100, true, true, false, false)]
    [InlineData(100, false, false, false, false)]
    [InlineData(100, true, true, true, false)]
    [InlineData(100, false, false, true, false)]
    [InlineData(100, true, false, true, true)]
    [InlineData(100, true, false, true, false, true)]
    [InlineData(100, true, false, true, false, true, true)]
    [InlineData(100, true, false, false, false, false, false, true)]
    [InlineData(100, true, false, true, false, false, false, true)]
    // The column's axis stands 4 ft deep (4.2 ft when placed) and its radius is 1 ft.
    [InlineData(100, true, false, false, false, false, false, false, 4.5)]
    [InlineData(100, true, false, false, false, false, false, false, 3.5)]
    [InlineData(100, true, false, true, false, false, false, false, 3.5)]
    [InlineData(100, true, false, false, false, false, false, true, 3.5)]
    [InlineData(100, true, false, false, false, false, false, true, 0, true)]
    [InlineData(100, true, false, false, false, true, true, false, 0, true)]
    [InlineData(100, false, false, false, false, false, false, false, 0, true)]
    [InlineData(100, true, false, false, false, false, false, false, 0, true, true)]
    // A joined column keeps its own solid in model space; only a column is read that way.
    [InlineData(100, true, false, false, false, false, false, false, 0, false, false, true)]
    [InlineData(100, true, false, false, false, false, false, true, 0, false, false, true, 1e-13)]
    [InlineData(100, true, false, true, false, false, false, false, 0, false, false, true)]
    // Two halves whose centrelines really differ are not one shaft.
    [InlineData(100, true, false, false, false, false, false, false, 0, false, false, false, 1e-3)]
    // A family may model its post along its own Y axis and stand it up with the placement.
    [InlineData(100, true, false, false, false, false, false, false, 0, false, false, false, 0, true)]
    [InlineData(100, true, false, true, false, false, false, true, 0, false, false, false, 0, true)]
    // A section that paints its surfaces gives a generic model the same outline.
    [InlineData(100, true, false, true, false, false, false, false, 0, false, false, false, 0, false, true)]
    [InlineData(100, true, false, true, false, false, false, false, 0, false, false, false, 0, true, true)]
    // So does a detail that paints its cuts.
    [InlineData(100, true, false, true, false, false, false, false, 0, false, false, false, 0, true, true, true)]
    [InlineData(100, true, false, false, false, false, false, false, 0, true, false, true, 0, false, false, false, true)]
    [InlineData(100, true, false, false, false, false, false, false, 0, true, false, false, 0, false, false, false, true)]
    public void Collect_ProjectsAVerifiedRoundShaftWithItsSurfacePattern(int scale, bool matchingPlacement,
        bool backingWall, bool genericModel, bool missingTangent, bool foregroundWall = false, bool opening = false,
        bool placed = false, double farClip = 0, bool elevation = false, bool sunlit = false, bool ownSolid = false,
        double axisNoise = 0, bool lying = false, bool section = false, bool detail = false, bool hidden = false)
    {
        var view = SectionView(900, [0, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, scale);
        view.ViewCrop = new ViewCropFrame(0, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -3, -1, 3, 6, true)
        {
            FarClip = farClip > 0 ? farClip : null,
        };
        var material = new Element { Id = 901, HasShadingAppearance = true, SerializedMaterialUsesRenderAppearance = true };
        Add(material, BuiltInParameter.MATERIAL_PARAM_COLOR, StorageType.Integer, 0xc0c0c0);
        var solid = new GeoBrepSolid { IsClosed = true, FaceIndices = [0, 1, 2, 3, 4, 5] };
        var symbol = new Element
        {
            Id = 902, NativeRootClassName = "FamilySymbol", Geometry = new GeometryData { BrepSolids = [solid] },
        };
        // A placed shaft has its cylinder off the symbol origin and turns about Z, so its centre needs the whole placement.
        double c = placed ? 0.8 : 1, s = placed ? 0.6 : 0;
        double[] axisOrigin = placed ? [0.5, 1, 0] : [0, 0, 0];
        double[] transform = lying
            ? [c, 0, s, s, 0, -c, 0, 1, 0, -4, placed ? 0.5 : 0, 0]
            : [c, -s, 0, s, c, 0, 0, 0, 1, -4, placed ? 0.5 : 0, 0];
        double[] Model(double[] point) => lying ? [point[0], point[2], -point[1]] : point;
        double[] Place(double[] point) =>
            [transform[9] + c * point[0] - s * point[1], transform[10] + s * point[0] + c * point[1], point[2]];
        double centreAcross = Place(axisOrigin)[1];
        // A far plane in front of the axis leaves the chord it cuts from the circle.
        double beyond = farClip > 0 ? Math.Max(0, -Place(axisOrigin)[0] - farClip) : 0;
        double halfWidth = Math.Sqrt(1 - beyond * beyond);
        var column = new Element
        {
            Id = 903, CategoryId = (int)(genericModel ? BuiltInCategory.OST_GenericModel : BuiltInCategory.OST_StructuralColumns),
            Geometry = new GeometryData
            {
                Instances = ownSolid ? [] : [new() { SymbolId = symbol.Id, Transform = transform }],
                BrepSolids = [solid],
            },
        };
        double half = Math.Sqrt(0.5);
        double[][] bottom = [[axisOrigin[0] + half, axisOrigin[1] + half, 0], [axisOrigin[0] - half, axisOrigin[1] + half, 0],
            [axisOrigin[0] - half, axisOrigin[1] - half, 0], [axisOrigin[0] + half, axisOrigin[1] - half, 0]];
        var top = bottom.Select(point => new[] { point[0], point[1], 4d }).ToArray();
        AddFace([.. bottom], [0, 0, -1], side: false);
        AddFace([.. top], [0, 0, 1], side: false);
        double[][] normals = [[0, 1, 0], [-1, 0, 0], [0, -1, 0], [1, 0, 0]];
        for (int i = 0; i < bottom.Length; i++)
        {
            int next = (i + 1) % bottom.Length;
            if (missingTangent && i == 0) continue;
            AddFace([bottom[i], bottom[next], top[next], top[i]], normals[i], side: true, handle: 277u + (uint)i / 2);
        }
        if (missingTangent) solid.FaceIndices.RemoveAt(solid.FaceIndices.Count - 1);
        if (!matchingPlacement) column.Geometry!.Faces[genericModel ? 2 : 0].OuterVertices![0][0] += 0.1;
        double wallDepth = foregroundWall ? -2 : -8;
        double wallTop = foregroundWall ? 1.5 : 2;
        var wall = QuadWall(905, [[wallDepth, -2, 0], [wallDepth, 2, 0], [wallDepth, 2, wallTop], [wallDepth, -2, wallTop]], [1, 0, 0]);
        wall.Geometry!.Faces[0].PlaneSurface = foregroundWall;
        if (opening)
            wall.Geometry.Faces[0].InnerVertices = [[[wallDepth, -1.2, 0.35], [wallDepth, 1.2, 0.35],
                [wallDepth, 1.2, 0.95], [wallDepth, -1.2, 0.95]]];
        var document = backingWall || foregroundWall ? Document(view, symbol, column, material, wall) : Document(view, symbol, column, material);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        document.RawData.OpaqueViewsWithSurfacePatterns = new HashSet<int> { view.Id };
        if (sunlit)
            document.RawData.ViewGroundShadows = new Dictionary<int, (double, double, int, int)>
                { [view.Id] = (Math.PI, Math.PI / 4, 1, 60) };
        var grid = new TfBlockDeserializer.PatternGrid(0, 0, 0, 0, 0.01, [0.001, 0.01], Target: 0, Orientation: 0);
        document.RawData.MaterialPatterns = new Dictionary<int, (int, int, int?)> { [material.Id] = (-1, 904, 0) };
        document.RawData.FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
            { [904] = ("Surface", [grid]) };

        (double, double, double, double)? window = detail ? (-3000, -2000, 3000, 2000) : null;
        var direction = (genericModel || elevation) && !section ? "east" : "section";
        var content = ElevationPrinter.Collect(document, direction, planeView: view, isDetail: detail, cropWindow: window)!;
        if (hidden)
        {
            var points = Assert.Single(content.Faces).Points;
            Assert.Equal(2 * FeetToMillimetres, points.Max(point => point.X) - points.Min(point => point.X), 6);
            column.Geometry!.Faces[1].GInfoFlags = 0x000882E4;
            var withoutCap = Assert.IsType<ElevationPrinter.ElevationContent>(ElevationPrinter.Collect(document, direction, planeView: view));
            var withoutCapPoints = Assert.Single(withoutCap.Faces).Points;
            Assert.Equal(points, withoutCapPoints);
            Assert.NotEmpty(withoutCap.Hatch!.DashedFaces);
            foreach (var face in column.Geometry!.Faces) face.GInfoFlags = 0x000882E4;
            Assert.Null(ElevationPrinter.Collect(document, direction, planeView: view, isDetail: detail, cropWindow: window));
            return;
        }
        if (matchingPlacement && !missingTangent && !sunlit && !(ownSolid && genericModel) && axisNoise < 1e-9)
        {
            var face = Assert.Single(content.Faces, face => content.Hatch!.DashedFaces.ContainsKey(face.Points));
            Assert.Equal((centreAcross - halfWidth) * FeetToMillimetres, face.Points.Min(point => point.X), 5);
            Assert.Equal((centreAcross + halfWidth) * FeetToMillimetres, face.Points.Max(point => point.X), 5);
            var hatch = Assert.Single(content.Hatch!.DashedFaces).Value;
            Assert.Same(grid, Assert.Single(hatch.Grids));
            var shaft = Assert.IsType<ElevationPrinter.RoundShaft>(hatch.Shaft);
            Assert.Equal(centreAcross * FeetToMillimetres, shaft.CenterX, 6);
            Assert.Equal(FeetToMillimetres, shaft.Radius, 6);
            double viewAngle = Math.Atan2(-centreAcross, -Place(axisOrigin)[0]);
            Assert.Equal((centreAcross + viewAngle) * FeetToMillimetres, shaft.AnchorX, 6);
            if (genericModel || elevation)
            {
                var outline = content.Edges.Where(edge => edge.CategoryId == column.CategoryId
                    && Math.Abs(edge.X1 - edge.X2) < 1e-6).ToList();
                Assert.Contains(outline,
                    edge => Math.Abs(edge.X1 - (centreAcross - halfWidth) * FeetToMillimetres) < 1e-5);
                Assert.Contains(outline,
                    edge => Math.Abs(edge.X1 - (centreAcross + halfWidth) * FeetToMillimetres) < 1e-5);
                if (foregroundWall)
                {
                    Assert.Equal(opening ? 4 : 2, outline.Count);
                    foreach (var edge in outline)
                    {
                        double low = Math.Min(edge.Y1, edge.Y2) / FeetToMillimetres;
                        double high = Math.Max(edge.Y1, edge.Y2) / FeetToMillimetres;
                        if (opening && low < wallTop)
                        {
                            Assert.Equal(0.35, low, 6);
                            Assert.Equal(0.95, high, 6);
                        }
                        else
                        {
                            Assert.Equal(wallTop, low, 6);
                            Assert.Equal(4, high, 6);
                        }
                    }
                }
            }
            if (scale == 50) Assert.Equal(192d / 255, Assert.Single(content.FaceFills!).Value!.Value, 6);
            else Assert.Null(content.FaceFills);
            if (backingWall)
            {
                var topEdges = content.Edges.Where(edge => edge.CategoryId == wall.CategoryId
                    && edge.Y1 == 2 * FeetToMillimetres && edge.Y2 == 2 * FeetToMillimetres).ToArray();
                Assert.Equal(2, topEdges.Length);
                Assert.All(topEdges, edge => Assert.True(Math.Max(edge.X1, edge.X2) <= -FeetToMillimetres + 0.01
                    || Math.Min(edge.X1, edge.X2) >= FeetToMillimetres - 0.01));
            }
        }
        else
        {
            // Curved sides that no shaft replaces may leave the view with nothing to draw.
            Assert.Null(content?.Hatch);
            Assert.All(content?.Faces ?? [], face => Assert.All(face.Points,
                point => Assert.InRange(point.X, -half * FeetToMillimetres, half * FeetToMillimetres)));
        }

        void AddFace(List<double[]> ring, double[] normal, bool side, uint handle = 0)
        {
            // The second half of the cylinder may carry a centreline and a radius that differ from the first.
            double[] centreline = handle == 278 ? [axisOrigin[0] + axisNoise, axisOrigin[1], axisOrigin[2]] : axisOrigin;
            double radius = handle == 278 ? 1 + axisNoise : 1;
            symbol.Geometry!.Faces.Add(new GeoFace
            {
                OuterVertices = ring.Select(Model).ToList(), Normal = Model(normal), PlaneSurface = !side,
                CurvedSurface = side, SourceFace = handle,
                AnalyticCylinderOrigin = side ? Model(centreline) : null,
                AnalyticCylinderAxis = side ? Model([0, 0, 1]) : null,
                AnalyticCylinderRadius = side ? radius : 0, RenderStyleId = material.Id,
            });
            column.Geometry!.Faces.Add(new GeoFace
            {
                OuterVertices = ring.Select(Place).ToList(),
                Normal = normal, PlaneSurface = !side, RenderStyleId = material.Id,
                CurvedSurface = ownSolid && side, SourceFace = ownSolid ? handle : 0,
                AnalyticCylinderOrigin = ownSolid && side ? Place(centreline) : null,
                AnalyticCylinderAxis = ownSolid && side ? [0, 0, 1] : null,
                AnalyticCylinderRadius = ownSolid && side ? radius : 0,
            });
        }
    }

    [Theory]
    [InlineData(false, BuiltInCategory.OST_Casework)]
    [InlineData(true, BuiltInCategory.OST_Casework)]
    [InlineData(false, BuiltInCategory.OST_StructuralColumns)]
    [InlineData(true, BuiltInCategory.OST_StructuralColumns)]
    [InlineData(false, BuiltInCategory.OST_PlumbingFixtures)]
    [InlineData(true, BuiltInCategory.OST_PlumbingFixtures)]
    [InlineData(false, BuiltInCategory.OST_Furniture)]
    [InlineData(true, BuiltInCategory.OST_Furniture)]
    [InlineData(false, BuiltInCategory.OST_StructuralFoundation)]
    [InlineData(true, BuiltInCategory.OST_StructuralFoundation)]
    [InlineData(false, BuiltInCategory.OST_SpecialityEquipment)]
    [InlineData(true, BuiltInCategory.OST_SpecialityEquipment)]
    public void Collect_UsesTheExactElementTableForPlacedFamiliesInOverviewSections(bool exactTable,
        BuiltInCategory category)
    {
        var view = SectionView(900, [0, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        var placed = QuadWall(901, [[-4, -4, 0], [-4, -1, 0], [-4, -1, 3], [-4, -4, 3]], [1, 0, 0],
            (int)category);
        var recovered = QuadWall(902, [[-4, 1, 0], [-4, 4, 0], [-4, 4, 3], [-4, 1, 3]], [1, 0, 0],
            (int)category);
        if (category != BuiltInCategory.OST_Casework)
        {
            recovered.NativeRootClassName = "FamilySymbol";
            recovered.NativeRootClassChain = ["FamilySymbol"];
        }
        else recovered.IsDiscovered = true;
        var document = Document(view, placed, recovered);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        document.RawData.OpaqueViewsWithSurfacePatterns = new HashSet<int> { view.Id };
        document.RawData.ElemTableIsExact = exactTable;

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        Assert.Contains(content.Edges, edge => edge.X1 < 0 && edge.X2 < 0);
        Assert.Equal(!exactTable, content.Edges.Any(edge => edge.X1 > 0 && edge.X2 > 0));
    }

    // The view looks along -X from x = 10 ft, so a far bound 4 ft away is the plane x = 6.
    private static Element FarClippedView(double? farClip, bool line = false)
    {
        var view = SectionView(900, [10, 0, 0]);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -10, -10, 10, 10, true)
        {
            FarClip = farClip, FarClipLine = line,
        };
        return view;
    }

    [Theory]
    [InlineData("section", false, false, false)]
    [InlineData("section", true, false, false)]
    [InlineData("section", true, true, false)]
    [InlineData("section", true, false, true)]
    [InlineData("section", true, true, true)]
    [InlineData("east", false, false, false)]
    [InlineData("east", true, false, false)]
    [InlineData("east", true, true, false)]
    public void Collect_ClipsAFaceAtTheFarBound(string direction, bool clips, bool line, bool cropped)
    {
        var view = FarClippedView(clips ? 4 : null, line);
        // The wall runs from x = 8 at y = 0 to x = 4 at y = 4, so it crosses the far plane at y = 2.
        var wall = QuadWall(901, [[8, 0, 0], [4, 4, 0], [4, 4, 3], [8, 0, 3]],
            [0.7071067811865476, 0.7071067811865476, 0]);
        wall.Geometry!.Faces[0].PlaneSurface = true;

        var edges = ElevationPrinter.Collect(Document(view, wall), direction, planeView: view,
            cropWindow: cropped ? (-1000, -1000, 5000, 2000) : null)!.Edges
            .Where(edge => edge.CategoryId == wall.CategoryId).ToList();

        double end = (clips ? 2 : 4) * FeetToMillimetres, top = 3 * FeetToMillimetres;
        Assert.Equal(end, edges.Max(edge => Math.Max(edge.X1, edge.X2)), 6);
        Assert.Contains(edges, edge => Math.Abs(edge.Y1 - top) < 1e-6 && Math.Abs(edge.Y2 - top) < 1e-6
            && Math.Abs(Math.Max(edge.X1, edge.X2) - end) < 1e-6);
        // Revit closes a clipped face with a line only in the "clip with line" mode.
        Assert.Equal(!clips || line,
            edges.Any(edge => Math.Abs(edge.X1 - end) < 1e-6 && Math.Abs(edge.X2 - end) < 1e-6));
    }

    // The view looks along -X from x = 0, so a near bound 3 ft in front of its origin is the plane x = 3.
    [Theory]
    [InlineData(null, false)]
    [InlineData(-0.5, false)]
    [InlineData(-3.0, true)]
    public void Collect_CutsTheViewAtANearBoundSavedInFrontOfItsOrigin(double? nearClip, bool drawn)
    {
        var view = SectionView(900, [0, 0, 0]);
        view.ViewCrop = new ViewCropFrame(0, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -5, -5, 5, 5, true)
        {
            NearClip = nearClip,
        };
        // The wall stands 2 ft in front of the view origin, its face toward the viewer.
        var wall = QuadWall(901, [[2, 0, 0], [2, 3, 0], [2, 3, 2], [2, 0, 2]], [1, 0, 0]);
        wall.Geometry!.Faces[0].PlaneSurface = true;

        var content = ElevationPrinter.Collect(Document(view, wall), "section", planeView: view);

        Assert.Equal(drawn, content?.Edges.Any(edge => edge.CategoryId == wall.CategoryId) == true);
    }

    // 0x88204 is a face of the solid, 0x8204 what remains of a face after a cut; a face with no flags read stays. A face an
    // instance places keeps no flags, only that it is a copy of such remains.
    [Theory]
    [InlineData(null, false, true)]
    [InlineData(0x88204u, false, true)]
    [InlineData(0x8204u, false, false)]
    [InlineData(null, true, false)]
    public void Collect_LeavesOutAFaceThatIsAnEarlierStateOfItsSolid(uint? flags, bool placedFromRetired, bool drawn)
    {
        var view = SectionView(900, [10, 0, 0]);
        var wall = QuadWall(901, [[7, 0, 0], [7, 3, 0], [7, 3, 2], [7, 0, 2]], [1, 0, 0]);
        wall.Geometry!.Faces[0].PlaneSurface = true;
        wall.Geometry.Faces[0].GInfoFlags = flags;
        wall.Geometry.Faces[0].PlacedFromRetired = placedFromRetired;

        var content = ElevationPrinter.Collect(Document(view, wall), "east", planeView: view);

        Assert.Equal(drawn, content?.Edges.Any(edge => edge.CategoryId == wall.CategoryId) == true);
    }

    [Theory]
    [InlineData(true, true, false, 2)]
    [InlineData(true, true, true, 2)]
    [InlineData(false, true, false, 0)]
    [InlineData(true, false, false, 0)]
    public void Collect_PrintsSavedSlopedWallOpeningsInPatternedElevations(
        bool patterned, bool sloped, bool cropped, int jambs)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        var wall = QuadWall(600, [[7, 0, 0], [7, 6, 0], [7, 6, 6], [7, 0, 6]], [1, 0, 0]);
        wall.Geometry!.Faces[0].PlaneSurface = true;
        wall.Geometry.Faces[0].InnerVertices =
            [[[7, 1, 1], [7, 1, 4], [7, 2.5, sloped ? 5 : 4], [7, 4, 4], [7, 4, 1]]];
        var document = Document(view, wall);
        if (patterned) document.RawData.OpaqueViewsWithSurfacePatterns = new HashSet<int> { view.Id };
        var crop = (2 * FeetToMillimetres, 0d, 6 * FeetToMillimetres, 6 * FeetToMillimetres);

        var content = ElevationPrinter.Collect(document, "east", planeView: view)!;
        var openings = content.Edges.Where(edge => !edge.IsCut && edge.CategoryId == wall.CategoryId
            && Math.Abs(edge.X1 - edge.X2) < 1e-6
            && Math.Abs(Math.Min(edge.Y1, edge.Y2) - FeetToMillimetres) < 1e-6
            && Math.Abs(Math.Max(edge.Y1, edge.Y2) - 4 * FeetToMillimetres) < 1e-6).ToArray();

        Assert.Equal(jambs, openings.Length);
        if (cropped)
        {
            var page = new PdfDocument().AddPage(PdfPageSize.A1.Landscape);
            ElevationPrinter.DrawContent(page, content, 100, 0, 0, clipRect: crop);
            Assert.Matches(@"(?m)^(34\.56 8\.64 m 34\.56 34\.56|34\.56 34\.56 m 34\.56 8\.64) l S$", page.Content);
            Assert.DoesNotMatch(@"(?m)^8\.64 [^\n]+ m 8\.64 [^\n]+ l S$", page.Content);
        }
    }

    [Theory]
    [InlineData(BuiltInCategory.OST_StructuralFraming, true)]
    [InlineData(BuiltInCategory.OST_GenericModel, false)]
    public void Collect_ClearsTheHoleOfAPlanarEndFaceOfAFramingMember(BuiltInCategory category, bool cleared)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        var member = QuadWall(600, [[7, 0, 0], [7, 4, 0], [7, 4, 4], [7, 0, 4]], [1, 0, 0], (int)category);
        member.Geometry!.Faces[0].PlaneSurface = true;
        member.Geometry.Faces[0].InnerVertices = [[[7, 1, 1], [7, 1, 3], [7, 3, 3], [7, 3, 1]]];

        var content = ElevationPrinter.Collect(Document(view, member), "east", planeView: view)!;

        var holes = content.FaceOpenings?.Values.SelectMany(rings => rings).ToList() ?? [];
        if (!cleared)
        {
            Assert.Empty(holes);
            return;
        }
        var hole = Assert.Single(holes);
        Assert.Equal(FeetToMillimetres, hole.Min(point => point.X), 6);
        Assert.Equal(3 * FeetToMillimetres, hole.Max(point => point.X), 6);
    }

    [Theory]
    [InlineData(2, 10, false)]
    [InlineData(3, 0, false)]
    [InlineData(1, 0, false)]
    [InlineData(2, 0, true)]
    public void Collect_DrawsAFramingMemberWithItsMediumGeometryInAMediumView(int detailLevel, double leftFeet, bool emptyMedium)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, detailLevel);
        var member = QuadWall(600, [[7, 0, 0], [7, 4, 0], [7, 4, 4], [7, 0, 4]], [1, 0, 0],
            (int)BuiltInCategory.OST_StructuralFraming);
        member.MediumGeometry = emptyMedium
            ? new GeometryData()
            : QuadWall(601, [[7, 10, 0], [7, 12, 0], [7, 12, 2], [7, 10, 2]], [1, 0, 0]).Geometry;

        var content = ElevationPrinter.Collect(Document(view, member), "east", planeView: view);

        // At Medium the member has its Medium faces, and none when it has none there; at the other levels the Fine ones.
        if (detailLevel == 2 && emptyMedium)
        {
            Assert.True(content == null || content.Faces.Count == 0);
            return;
        }
        Assert.Equal(leftFeet * FeetToMillimetres, content!.Faces.Min(face => face.Points.Min(point => point.X)), 6);
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    public void Collect_InksOnlyTheVisibleFarOutlineOfAnOpaqueRoofSlope(bool opaque, bool front, bool expected)
    {
        var view = FarClippedView(4);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        var roof = QuadWall(901, [[8, 0, 2], [8, 4, 2], [4, 4, 2.5], [4, 0, 2.5]],
            front ? [1 / Math.Sqrt(65), 0, 8 / Math.Sqrt(65)] : [-1 / Math.Sqrt(65), 0, -8 / Math.Sqrt(65)],
            (int)BuiltInCategory.OST_Roofs);
        roof.Geometry!.Faces[0].PlaneSurface = true;
        var wall = QuadWall(902, [[9, 0, 0], [9, 1, 0], [9, 1, 4], [9, 0, 4]], [1, 0, 0]);
        var document = Document(view, roof, wall);
        if (opaque) document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;
        var edges = content.Edges.Where(edge => edge.CategoryId == roof.CategoryId);
        if (!expected)
        {
            Assert.Empty(edges);
            return;
        }
        var edge = Assert.Single(edges);
        Assert.False(edge.IsCut);
        Assert.Equal(-6 * FeetToMillimetres, edge.NearDepth!.Value, 6);
        Assert.Equal(2.25 * FeetToMillimetres, edge.Y1, 6);
        Assert.Equal(edge.Y1, edge.Y2, 6);
        Assert.Equal(FeetToMillimetres, Math.Min(edge.X1, edge.X2), 6);
        Assert.Equal(4 * FeetToMillimetres, Math.Max(edge.X1, edge.X2), 6);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Collect_UsesTheRoofInteriorCategoryForAVisibleShallowRidge(bool hidden)
    {
        var projected = CollectShallowRoofRidge(valley: false, hidden);
        if (hidden)
        {
            Assert.Empty(projected);
            return;
        }
        var edge = Assert.Single(projected);
        Assert.False(edge.IsCut);
        Assert.Equal(3 * FeetToMillimetres, edge.Y1, 6);
        Assert.Equal(edge.Y1, edge.Y2, 6);
        Assert.Equal(FeetToMillimetres, Math.Min(edge.X1, edge.X2), 6);
        Assert.Equal(4 * FeetToMillimetres, Math.Max(edge.X1, edge.X2), 6);
    }

    [Fact]
    public void Collect_DoesNotPrintAValleyAsAnUpperRoofRidge()
    {
        Assert.Empty(CollectShallowRoofRidge(valley: true, hidden: false));
    }

    private static List<ElevationPrinter.CollectedEdge> CollectShallowRoofRidge(bool valley, bool hidden)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        (double X, double Z)[] profile = [(7, valley ? 2.8 : 3), (8, 2.9), (8, 1), (6, 1), (6, 2.9)];
        var faces = profile.Zip(profile.Skip(1).Append(profile[0]), (a, b) =>
        {
            double dx = b.X - a.X, dz = b.Z - a.Z;
            double length = Math.Sqrt(dx * dx + dz * dz);
            return new GeoFace
            {
                Normal = [-dz / length, 0, dx / length], PlaneSurface = true,
                OuterVertices = [[a.X, 0, a.Z], [a.X, 4, a.Z], [b.X, 4, b.Z], [b.X, 0, b.Z]],
            };
        }).ToList();
        faces.Add(new() { PlaneSurface = true, Normal = [0, -1, 0], OuterVertices = profile.Select(p => new double[] { p.X, 0, p.Z }).ToList() });
        faces.Add(new() { PlaneSurface = true, Normal = [0, 1, 0], OuterVertices = profile.Select(p => new double[] { p.X, 4, p.Z }).ToList() });
        var roof = new Element
        {
            Id = 901, CategoryId = (int)BuiltInCategory.OST_Roofs,
            Geometry = new() { Faces = faces, BrepSolids = [new() { IsClosed = true, FaceIndices = [.. Enumerable.Range(0, faces.Count)] }] },
        };
        var wall = QuadWall(902, [[9, 0, 0], [9, 1, 0], [9, 1, 4], [9, 0, 4]], [1, 0, 0]);
        const int ridge = (int)BuiltInCategory.OST_RoofsInteriorEdges;
        var document = Document(view, roof, wall);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        if (hidden) document.RawData.ViewHiddenCategories = new Dictionary<int, HashSet<int>> { [view.Id] = [ridge] };

        return ElevationPrinter.Collect(document, "section", planeView: view)!.Edges
            .Where(edge => edge.CategoryId == ridge).ToList();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Collect_KeepsTheFarCutThroughADetailWindow(bool line)
    {
        var view = FarClippedView(4, line);
        // The far plane cuts the wall at y = 2, and the 3000 by 2200 mm window then cuts off its top.
        var wall = QuadWall(901, [[8, 0, 0], [4, 4, 0], [4, 4, 5], [8, 0, 3]],
            [0.7071067811865476, 0.7071067811865476, 0]);
        wall.Geometry!.Faces[0].PlaneSurface = true;

        var edges = ElevationPrinter.Collect(Document(view, wall), "section", planeView: view,
            window: (3000, 2200), isDetail: true)!.Edges.Where(edge => edge.CategoryId == wall.CategoryId).ToList();

        double end = 2 * FeetToMillimetres;
        Assert.Contains(edges, edge => Math.Abs(edge.Y1 - 1100) < 1e-6 && Math.Abs(edge.Y2 - 1100) < 1e-6
            && Math.Abs(Math.Max(edge.X1, edge.X2) - end) < 1e-6);
        Assert.Equal(line, edges.Any(edge => Math.Abs(edge.X1 - end) < 1e-6 && Math.Abs(edge.X2 - end) < 1e-6));
    }

    [Theory]
    [InlineData(false, 1, 3, 2.0)]
    [InlineData(false, 3, 3.5, null)]
    [InlineData(true, 1, 3, 3.0)]
    public void Collect_CutsTheOpeningsOfAFaceAtTheFarBound(bool unclipped, double from, double to, double? end)
    {
        var view = FarClippedView(unclipped ? null : 4);
        var wall = QuadWall(901, [[8, 0, 0], [4, 4, 0], [4, 4, 3], [8, 0, 3]],
            [0.7071067811865476, 0.7071067811865476, 0]);
        wall.Geometry!.Faces[0].PlaneSurface = true;
        wall.Geometry.Faces[0].InnerVertices =
            [[[8 - from, from, 1], [8 - to, to, 1], [8 - to, to, 2], [8 - from, from, 2]]];

        var content = ElevationPrinter.Collect(Document(view, wall), "section", planeView: view)!;
        var openings = content.FaceOpenings?.Values.SelectMany(rings => rings).ToList() ?? [];

        if (end is not double right)
        {
            Assert.Empty(openings);
            return;
        }
        var opening = Assert.Single(openings);
        Assert.Equal(from * FeetToMillimetres, opening.Min(point => point.X), 6);
        Assert.Equal(right * FeetToMillimetres, opening.Max(point => point.X), 6);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Collect_ClipsASiteSilhouetteAtTheFarBound(bool clips)
    {
        var view = FarClippedView(clips ? 4 : null);
        var plant = QuadWall(901, [[8, 0, 0], [4, 4, 0], [4, 4, 3]], [0.7071067811865476, 0.7071067811865476, 0],
            (int)BuiltInCategory.OST_Entourage);
        plant.SerializedOwnElementClassId = 1794;
        plant.Geometry!.Faces[0].PolygonMesh = true;

        var content = ElevationPrinter.Collect(Document(view, plant), "east", planeView: view)!;

        Assert.Equal((clips ? 2 : 4) * FeetToMillimetres,
            content.SiteSilhouettes!.SelectMany(ring => ring).Max(point => point.X), 6);
    }

    [Theory]
    [InlineData("section", false)]
    [InlineData("section", true)]
    [InlineData("east", false)]
    [InlineData("east", true)]
    public void Collect_OmitsWhatStandsBeyondTheFarBound(string direction, bool clips)
    {
        var view = FarClippedView(clips ? 4 : null);
        var near = QuadWall(901, [[8, -4, 0], [8, -2, 0], [8, -2, 3], [8, -4, 3]], [1, 0, 0]);
        var beyond = QuadWall(902, [[3, 6, 0], [3, 8, 0], [3, 8, 3], [3, 6, 3]], [1, 0, 0]);
        // A view-facing line of an insert prints apart from its faces.
        var window = QuadWall(903, [[9, -8, 0], [9, -6, 0], [9, -6, 3], [9, -8, 3]], [1, 0, 0],
            (int)BuiltInCategory.OST_Windows);
        window.Geometry!.ViewFacingLines = [new([5, 1, 1], [5, 3, 1], [-1, 0, 0], 700, null)];

        var content = ElevationPrinter.Collect(Document(view, near, beyond, window), direction, planeView: view)!;

        Assert.Contains(content.Edges, edge => Math.Min(edge.X1, edge.X2) < 0);
        Assert.Equal(!clips, content.Edges.Any(edge => Math.Min(edge.X1, edge.X2) > 5 * FeetToMillimetres));
        Assert.Equal(!clips, content.Edges.Any(edge => edge.ViewLineStyleId == 700));
        Assert.Equal((clips ? -2 : 8) * FeetToMillimetres, content.MaxX, 6);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Collect_ClipsTheTerrainBehindTheBuildingAtTheFarBound(bool clips)
    {
        var view = FarClippedView(clips ? 4 : null);
        // The wall frames the drawing; context outside that frame is not printed at all.
        var near = QuadWall(901, [[9, -1, 0], [9, 5, 0], [9, 5, 5], [9, -1, 5]], [1, 0, 0]);
        // A slope from x = 8 up to x = 4 that spreads 4 ft along the view.
        var terrain = QuadWall(902, [[8, 0, 0], [8, 4, 0], [4, 4, 4], [4, 0, 4]],
            [0.7071067811865476, 0, 0.7071067811865476], (int)BuiltInCategory.OST_Topography);

        var content = ElevationPrinter.Collect(Document(view, near, terrain), "east", planeView: view)!;

        Assert.Equal((clips ? 2 : 4) * FeetToMillimetres, Assert.Single(content.Context).Points.Max(point => point.Y), 6);
    }

    [Fact]
    public void Collect_MeasuresTheFarBoundOfAJoggedSectionFromTheViewOrigin()
    {
        var view = FarClippedView(4);
        view.SectionViewerId = 800;
        // Right of y = 2 the cut plane steps 3 ft deeper, to x = 7; the far bound stays at x = 6.
        var first = QuadWall(901, [[8, -3, 0], [8, 0, 0], [8, 0, 3], [8, -3, 3]], [1, 0, 0]);
        var inside = QuadWall(902, [[6.5, 3, 4], [6.5, 6, 4], [6.5, 6, 5], [6.5, 3, 5]], [1, 0, 0]);
        var beyond = QuadWall(903, [[5.5, 3, 0], [5.5, 6, 0], [5.5, 6, 3], [5.5, 3, 3]], [1, 0, 0]);
        var document = Document(view, first, inside, beyond);
        document.RawData.SectionViews = new Dictionary<int, (int, double, IReadOnlyList<double[]>?)>
        {
            [800] = (-1, 0, [[10, -5, 0], [10, 2, 0], [7, 2, 0], [7, 8, 0]]),
        };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;
        var deeper = content.SectionBands![1].Content.Edges.Where(edge => Math.Min(edge.X1, edge.X2) > 0).ToList();

        Assert.Contains(deeper, edge => Math.Max(edge.Y1, edge.Y2) > 4 * FeetToMillimetres);
        Assert.DoesNotContain(deeper, edge => Math.Min(edge.Y1, edge.Y2) < 3.5 * FeetToMillimetres);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Collect_UsesTheSavedJogToChangeSectionDepth(bool reversed)
    {
        const int viewerId = 800;
        var view = new Element
        {
            Id = 900, SectionViewerId = viewerId, ViewOrigin = [0, 0, 0], ViewDirection = [0, 1, 0],
            ViewHorizontalDirection = [1, 0, 0], ViewVerticalDirection = [0, 0, 1],
        };
        var near = QuadWall(200, [[-1, 2, 0], [5, 2, 0], [5, 2, 6], [-1, 2, 6]], [0, -1, 0]);
        var far = QuadWall(201, [[-1, 4, 0], [5, 4, 0], [5, 4, 3], [-1, 4, 3]], [0, -1, 0]);
        var document = Document(view, near, far);
        double[][] frontCut = [[0, 0, 0], [2, 0, 0], [2, 3, 0], [4, 3, 0]];
        if (reversed) Array.Reverse(frontCut);
        document.RawData.SectionViews = new Dictionary<int, (int, double, IReadOnlyList<double[]>?)>
            { [viewerId] = (-1, 0, frontCut) };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;
        var bands = content.SectionBands!;

        Assert.Equal(2, bands.Count);
        Assert.Equal(double.NegativeInfinity, bands[0].Left);
        Assert.Equal(2 * FeetToMillimetres, bands[0].Right, 6);
        Assert.Equal(bands[0].Right, bands[1].Left);
        Assert.Equal(double.PositiveInfinity, bands[1].Right);
        Assert.Equal(6 * FeetToMillimetres, bands[0].Content.MaxY, 6);
        Assert.Equal(3 * FeetToMillimetres, bands[1].Content.MaxY, 6);
        var page = new PdfDocument().AddPage(PdfPageSize.A1.Landscape);
        ElevationPrinter.DrawContent(page, content, 100, 0, 0, 0.82);
        Assert.Matches(@"(?m)^(0 51\.84 m 25\.92 51\.84|25\.92 51\.84 m 0 51\.84) l S$", page.Content);
        Assert.Matches(@"(?m)^(25\.92 25\.92 m 51\.84 25\.92|51\.84 25\.92 m 25\.92 25\.92) l S$", page.Content);
        var detail = ElevationPrinter.Collect(document, "section", planeView: view, isDetail: true,
            cropWindow: (0, 0, 500, 2000))!;
        Assert.Null(detail.SectionBands);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DrawContent_PaintsTheNearJogEdgeAfterTheDeeperFill(bool nearOnRight)
    {
        const double jog = 500, width = 1000;
        var edge = new ElevationPrinter.CollectedEdge(jog, 100, jog, 400, 200, 200, -1, -1, 0, 0, 0, 0);
        var near = new ElevationPrinter.ElevationContent([], [], [], [], [edge], 0, 0, width, 500);
        var far = near with
        {
            Faces = [([(0, 0), (width, 0), (width, 500), (0, 500)], 600, false)],
            Edges = [],
        };
        var left = new ElevationPrinter.SectionBand(0, jog, nearOnRight ? 500 : 0, nearOnRight ? far : near);
        var right = new ElevationPrinter.SectionBand(jog, width, nearOnRight ? 0 : 500, nearOnRight ? near : far);
        var page = new PdfDocument().AddPage(PdfPageSize.A1.Landscape);

        ElevationPrinter.DrawContent(page, near with { SectionBands = [left, right] }, 100, 0, 0, 0.82);

        int fill = page.Content.IndexOf(" h f", StringComparison.Ordinal);
        int stroke = page.Content.IndexOf(" l S", StringComparison.Ordinal);
        Assert.True(fill >= 0 && stroke > fill, page.Content);
    }

    [SkippableFact]
    public void SampleFile_UsesTheNativeCutDepthInBuildingSection()
    {
        string path = TestFiles.TryFind("Test_2022.rvt") ?? TestFiles.Find("rac_basic_sample_project.rvt");
        var document = RvtDocument.Open(path);
        var view = Assert.Single(document.Elements, element =>
            element.CategoryId == (int)BuiltInCategory.OST_Views && element.Name == "Building Section");
        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;
        var deeperBand = content.SectionBands![1];

        Assert.Equal(13.316265 * FeetToMillimetres, deeperBand.Left, 3);
        Assert.Contains(deeperBand.Content.Edges, edge => edge.IsCut
            && edge.CategoryId == (int)BuiltInCategory.OST_Roofs
            && Math.Max(edge.X1, edge.X2) - Math.Max(deeperBand.Left, Math.Min(edge.X1, edge.X2)) > 10_000);
    }

    [Theory]
    [InlineData(BuiltInCategory.OST_Walls, 8, true, false, 1)]
    [InlineData(BuiltInCategory.OST_Walls, 6, true, false, 1)]
    [InlineData(BuiltInCategory.OST_Walls, 5, true, false, 0)]
    [InlineData(BuiltInCategory.OST_Walls, 10, true, false, 0)]
    [InlineData(BuiltInCategory.OST_Walls, 8, false, false, 0)]
    [InlineData(BuiltInCategory.OST_Walls, 8, true, true, 2)]
    [InlineData(BuiltInCategory.OST_Stairs, 8, true, false, 1)]
    [InlineData(BuiltInCategory.OST_Stairs, 8, true, true, 2)]
    [InlineData(BuiltInCategory.OST_Stairs, 8, false, false, 0)]
    public void Collect_ProjectsTheSolidBoundaryBetweenSectionPlanes(
        BuiltInCategory category, double center, bool closed, bool covered, int spans)
    {
        const int viewerId = 800;
        var view = SectionView(900, [10, 0, 0]);
        view.SectionViewerId = viewerId;
        var geometry = ZoneBox(0, 4, 0, 4);
        foreach (var face in geometry.Faces)
            foreach (var point in face.OuterVertices!)
                point[0] = center + (point[0] - 10) / 4;
        geometry.BrepSolids = [new() { IsClosed = closed, FaceIndices = [0, 1, 2, 3, 4, 5] }];
        var solid = new Element { Id = 600, CategoryId = (int)category, Geometry = geometry };
        var occluder = QuadWall(601, [[9, 1, 1], [9, 3, 1], [9, 3, 3], [9, 1, 3]], [1, 0, 0]);
        var document = covered ? Document(view, solid, occluder) : Document(view, solid);
        document.RawData.SectionViews = new Dictionary<int, (int, double, IReadOnlyList<double[]>?)>
        {
            [viewerId] = (-1, 0, [[10, -3, 0], [10, 2, 0], [6, 2, 0], [6, 6, 0]]),
        };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;
        var edges = content.SectionBands![0].Content.Edges.Where(edge => edge.EdgeDepth != null)
            .OrderBy(edge => Math.Min(edge.Y1, edge.Y2)).ToArray();

        Assert.Equal(spans, edges.Length);
        foreach (var edge in edges)
        {
            Assert.Equal(2 * FeetToMillimetres, edge.X1, 6);
            Assert.Equal(edge.X1, edge.X2);
            Assert.False(edge.IsCut);
            Assert.Equal((int)category, edge.CategoryId);
        }
        if (covered)
        {
            Assert.Equal(FeetToMillimetres, Math.Max(edges[0].Y1, edges[0].Y2), 6);
            Assert.Equal(3 * FeetToMillimetres, Math.Min(edges[1].Y1, edges[1].Y2), 6);
        }
    }

    [Fact]
    public void TrimProjectedEdgesAtCuts_PreservesTheCutAndUncoveredProjection()
    {
        var projection = new ElevationPrinter.CollectedEdge(0, 0, 1000, 0, 100, 100, 0, -1, 0, 0, 0, 0);
        var cut = projection with { X1 = 250, X2 = 750, Depth = 0, MidDepth = 0, IsCut = true };
        var parallel = projection with { Y1 = 2, Y2 = 2 };
        var symbol = projection with { ViewLineStyleId = 7 };
        var result = ElevationPrinter.TrimProjectedEdgesAtCuts([projection, cut, parallel, symbol]).ToArray();

        Assert.Contains(cut, result);
        Assert.Contains(parallel, result);
        Assert.Contains(symbol, result);
        Assert.Equal(new[] { (0.0, 250.0), (750.0, 1000.0) },
            result.Where(edge => !edge.IsCut && edge.ViewLineStyleId == 0 && edge.Y1 == 0)
                .Select(edge => (edge.X1, edge.X2)));
    }

    [Theory]
    [InlineData(2, 0, 1)]
    [InlineData(3, 0, 2)]
    [InlineData(2, 150, 2)]
    public void DrawContent_TrimsProjectionOnlyBehindACutWithACoveringPen(int cutPen, double cutDepth, int strokeCount)
    {
        int walls = (int)BuiltInCategory.OST_Walls, roofs = (int)BuiltInCategory.OST_Roofs;
        var projection = new ElevationPrinter.CollectedEdge(0, 300, 1000, 300, 100, 100, 0, -1,
            0, 0, 0, 0, CategoryId: roofs);
        var cut = projection with { X1 = 1000, X2 = 0, Depth = cutDepth, MidDepth = cutDepth, IsCut = true };
        var content = new ElevationPrinter.ElevationContent([], [], [], [], [projection, cut], 0, 0, 1000, 600);
        var document = Document();
        document.RawData.GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
        {
            [1] = (walls, -1, 1, 1, 0, 0),
            [2] = (roofs, -1, 2, cutPen, 0, 0),
        };
        document.RawData.PenWidthTable = (new Dictionary<int, double[]>
        {
            [100] = [0.54 / 864, 1.0 / 864, 0.26 / 864],
        }, []);
        var page = new PdfDocument().AddPage(PdfPageSize.A1.Landscape);

        ElevationPrinter.DrawContent(page, content, 100, 0, 0, 0.82,
            document: document, clipRect: (0, 0, 1000, 600));

        Assert.Equal(strokeCount, System.Text.RegularExpressions.Regex.Matches(page.Content, @"(?m) l S$").Count);
        Assert.Contains(cutPen == 2 ? "1 w" : "0.26 w", page.Content);
    }

    [Fact]
    public void MergeOverlaps_PreservesTheWiderCutPenOnlyWhereItsSourceSpans()
    {
        int walls = (int)BuiltInCategory.OST_Walls;
        int floors = (int)BuiltInCategory.OST_Floors;
        var wall = new ElevationPrinter.CollectedEdge(0, 0, 1000, 0, 0, 0, -1, -1, 1, 0, 0, 0,
            IsCut: true, CategoryId: walls);
        var slab = wall with { X1 = 400, X2 = 850, CategoryId = floors };
        var separateSlab = slab with { X1 = 1200, X2 = 1400 };

        var result = ElevationPrinter.MergeOverlaps([wall, slab, separateSlab],
            edge => edge.CategoryId == floors ? 0.7 : 0.35);

        Assert.Equal(new[] { (0.0, 400.0, walls), (400.0, 850.0, floors), (850.0, 1000.0, walls),
                (1200.0, 1400.0, floors) },
            result.OrderBy(edge => edge.X1).Select(edge => (edge.X1, edge.X2, edge.CategoryId)));
    }

    [Fact]
    public void MergeOverlaps_GivesALineJoinedFromPiecesNoWholeEdge()
    {
        // A later pass may drop the pieces of one edge by that edge, which must not take another edge's ink along.
        var whole = new ElevationPrinter.CollectedEdge(0, 0, 1000, 0, 0, 0, 0, -1, 1000, 0, 0, 0);
        var piece = whole with { X2 = 600, Unsliced = whole };
        var other = whole with { X1 = 400, X2 = 900, FaceA = 1 };
        var lone = piece with { X1 = 1200, X2 = 1400 };
        // A line another edge only doubles, without lengthening it, is still the piece it was.
        var doubled = piece with { X1 = 1600, X2 = 1900 };
        var inner = other with { X1 = 1700, X2 = 1800 };

        var result = ElevationPrinter.MergeOverlaps([piece, other, lone, doubled, inner])
            .OrderBy(edge => edge.X1).ToList();

        Assert.Equal(new[] { (0.0, 900.0), (1200.0, 1400.0), (1600.0, 1900.0) },
            result.Select(edge => (edge.X1, edge.X2)));
        Assert.Null(result[0].Unsliced);
        Assert.Same(whole, result[1].Unsliced);
        Assert.Same(whole, result[2].Unsliced);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MergeOverlaps_KeepsOpposedLinesOnBothSidesOfTheOrigin(bool horizontal)
    {
        // The two sides of a closed outline run opposite ways; centred on the origin they are 1.8 m apart.
        var first = horizontal
            ? new ElevationPrinter.CollectedEdge(0, 914.4, 914.4, 914.4, 0, 0, 0, -1, 1000, 0, 0, 0)
            : new ElevationPrinter.CollectedEdge(914.4, 0, 914.4, 914.4, 0, 0, 0, -1, 1000, 0, 0, 0);
        var second = horizontal
            ? first with { X1 = 914.4, Y1 = -914.4, X2 = 0, Y2 = -914.4 }
            : first with { X1 = -914.4, Y1 = 914.4, X2 = -914.4, Y2 = 0 };

        Assert.Equal(2, ElevationPrinter.MergeOverlaps([first, second]).Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MergeOverlaps_JoinsOpposedSpansOfOneLine(bool horizontal)
    {
        var first = horizontal
            ? new ElevationPrinter.CollectedEdge(0, 500, 600, 500, 0, 0, 0, -1, 1000, 0, 0, 0)
            : new ElevationPrinter.CollectedEdge(500, 0, 500, 600, 0, 0, 0, -1, 1000, 0, 0, 0);
        var second = horizontal ? first with { X1 = 900, X2 = 400 } : first with { Y1 = 900, Y2 = 400 };

        var union = Assert.Single(ElevationPrinter.MergeOverlaps([first, second]));

        Assert.Equal(900, horizontal ? Math.Abs(union.X2 - union.X1) : Math.Abs(union.Y2 - union.Y1), 9);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void ResolveRoofWallCutJoins_UsesProjectionPenOnOppositeCutFaces(bool opposite, bool reverse)
    {
        var roof = new List<(double X, double Y)> { (0, 0), (10, 0), (10, 8), (0, 8) };
        var wall = new List<(double X, double Y)> { (0, 3), (0, 10), (-5, 10), (-5, 3) };
        if (!opposite)
            wall = [(0, 3), (5, 3), (5, 10), (0, 10)];
        if (reverse)
            wall.Reverse();

        const int roofs = (int)BuiltInCategory.OST_Roofs;
        const int walls = (int)BuiltInCategory.OST_Walls;
        var roofCut = new ElevationPrinter.CollectedEdge(0, 0, 0, 8, 1, 1, -1, -1, 1, 0, 0, 2,
            IsCut: true, CategoryId: roofs);
        var wallCut = roofCut with { Y1 = 3, Y2 = 10, CategoryId = walls };
        var result = ElevationPrinter.ResolveRoofWallCutJoins([roofCut, wallCut], [roof], [wall], 1, (1, 0, 0, 2));

        if (opposite)
        {
            Assert.Equal(new[] { (0.0, 3.0, true), (3.0, 8.0, false), (8.0, 10.0, true) },
                result.OrderBy(edge => edge.Y1).Select(edge => (edge.Y1, edge.Y2, edge.IsCut)));
        }
        else
        {
            Assert.Equal(new[] { roofCut, wallCut }, result);
        }
    }

    [Fact]
    public void ResolveRoofWallCutJoins_RemovesOnlyTheSeamInsideTheContinuedCore()
    {
        List<(double X, double Y)> roof = [(0, 10), (20, 20), (20, 25), (0, 15)];
        List<(double X, double Y)> wall = [(4, 0), (16, 0), (16, 18), (4, 12)];
        var boundary = new ElevationPrinter.CollectedEdge(0, 10, 20, 20, 0, 0, -1, -1, 0, 0, 0, 0,
            IsCut: true, CategoryId: (int)BuiltInCategory.OST_Roofs);
        var core = boundary with { X1 = 6, Y1 = 13, X2 = 14, Y2 = 17, IsCut = false };

        var edges = ElevationPrinter.ResolveRoofWallCutJoins([boundary], [roof], [wall], 0, (0, 0, 1, 0), [core]);

        Assert.Equal(new[] { (0d, 4d, true), (4d, 6d, false), (14d, 16d, false), (16d, 20d, true) },
            edges.OrderBy(edge => edge.X1).Select(edge => (edge.X1, edge.X2, edge.IsCut)));
    }

    [Theory]
    [InlineData(BuiltInCategory.OST_Walls, true)]
    [InlineData(BuiltInCategory.OST_Walls, false)]
    [InlineData(BuiltInCategory.OST_Stairs, true)]
    [InlineData(BuiltInCategory.OST_Stairs, false)]
    [InlineData(BuiltInCategory.OST_Walls, true, 100)]
    [InlineData(BuiltInCategory.OST_Walls, false, 100)]
    public void Collect_CapsFineSectionWallsAndStairsOnlyWhenTheirSolidsAreClosed(
        BuiltInCategory category, bool closed, int scale = 20)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, scale);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, 3);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -1, -1, 5, 5, true);
        var element = QuadWall(901, [[11, 0, 0], [11, 2, 0], [11, 2, 2], [11, 0, 2]], [1, 0, 0], (int)category);
        element.BoundingBox = [9, 0, 0, 11, 2, 2];
        var geometry = element.Geometry!;
        geometry.Faces.AddRange([
            Face([[9, 0, 0], [9, 0, 2], [9, 2, 2], [9, 2, 0]], [-1, 0, 0]),
            Face([[9, 0, 0], [11, 0, 0], [11, 0, 2], [9, 0, 2]], [0, -1, 0]),
            Face([[9, 2, 0], [9, 2, 2], [11, 2, 2], [11, 2, 0]], [0, 1, 0]),
            Face([[9, 0, 0], [9, 2, 0], [11, 2, 0], [11, 0, 0]], [0, 0, -1]),
            Face([[9, 0, 2], [11, 0, 2], [11, 2, 2], [9, 2, 2]], [0, 0, 1]),
        ]);
        var material = new Element { Id = 902, CategoryId = (int)BuiltInCategory.OST_Materials };
        foreach (var face in geometry.Faces)
        {
            face.PlaneSurface = true;
            if (category == BuiltInCategory.OST_Stairs) face.RenderStyleId = material.Id;
        }
        geometry.BrepSolids = [new() { IsClosed = closed, FaceIndices = [0, 1, 2, 3, 4, 5] }];
        var projection = QuadWall(903, [[9.5, -0.5, 1], [9.5, 2.5, 1], [9.5, 2.5, 1.5], [9.5, -0.5, 1.5]],
            [1, 0, 0], (int)BuiltInCategory.OST_Furniture);
        projection.Geometry!.Faces[0].PlaneSurface = true;
        var document = Document(view, element, material, projection);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };

        var content = ElevationPrinter.Collect(document, "section", planeView: view, viewportScale: scale)!;

        if (closed)
            Assert.Equal(4 * FeetToMillimetres * FeetToMillimetres,
                Math.Abs(PlanPrinter.SignedArea(Assert.Single(content.DetailCutFaces!))), 6);
        else
            Assert.Null(content.DetailCutFaces);
        Assert.Contains(content.Edges, edge => edge.IsCut && edge.CategoryId == (int)category);
        if (scale == 100)
        {
            var projected = content.Edges.Where(edge => edge.CategoryId == projection.CategoryId
                && edge.Y1 == FeetToMillimetres && edge.Y2 == edge.Y1).ToList();
            Assert.Contains(projected, edge => Math.Min(edge.X1, edge.X2) < 0);
            Assert.Contains(projected, edge => Math.Max(edge.X1, edge.X2) > 2 * FeetToMillimetres);
            Assert.Equal(closed, projected.All(edge => Math.Max(edge.X1, edge.X2) <= 1e-6
                || Math.Min(edge.X1, edge.X2) >= 2 * FeetToMillimetres - 1e-6));
        }

        static GeoFace Face(double[][] points, double[] normal) => new() { OuterVertices = [.. points], Normal = normal };
    }

    [Theory]
    [InlineData(false, true, true, true)]
    [InlineData(true, true, true, false)]
    [InlineData(true, false, true, true)]
    [InlineData(true, true, false, true)]
    public void AmbientOcclusion_IgnoresExitHitsBetweenVerifiedStairSolids(
        bool oneSided, bool exitHit, bool stairReceiver, bool castsShadow)
    {
        var ambient = new ElevationPrinter.AmbientOcclusion(0.5, (0, 0, 10, 10));
        var up = System.Numerics.Vector3.UnitZ;
        ambient.AddOccluder(
            [new(-100, -100, -20), new(100, -100, -20), new(100, 100, -20), new(-100, 100, -20)],
            exitHit ? -up : up, frontFaceOnly: oneSided);
        List<(double X, double Y)> receiver = [(0, 0), (10, 0), (10, 10), (0, 10)];
        ambient.AddReceiver(receiver, null, System.Numerics.Vector3.Zero, -up, ignoreStairExitHits: stairReceiver);

        Assert.Equal(castsShadow, ambient.Calculate()?.ContainsKey(receiver) == true);
    }

    [Theory]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    public void AmbientOcclusion_UsesProjectedOccludersForAnAlignedStairFace(
        bool edgeOn, bool projectOccluders, bool castsShadow)
    {
        var ambient = new ElevationPrinter.AmbientOcclusion(0.5, (0, 0, 10, 10));
        if (edgeOn)
            ambient.AddOccluder(
                [new(-20, -100, -100), new(-20, 100, -100), new(-20, 100, 0), new(-20, -100, 0)],
                System.Numerics.Vector3.UnitX);
        else
            ambient.AddOccluder(
                [new(-100, -100, -20), new(100, -100, -20), new(100, 100, -20), new(-100, 100, -20)],
                System.Numerics.Vector3.UnitZ);
        List<(double X, double Y)> receiver = [(0, 0), (10, 0), (10, 10), (0, 10)];
        ambient.AddReceiver(receiver, null, System.Numerics.Vector3.Zero, -System.Numerics.Vector3.UnitZ,
            ignoreEdgeOnHits: projectOccluders);

        Assert.Equal(castsShadow, ambient.Calculate()?.ContainsKey(receiver) == true);
    }

    [Theory]
    [InlineData(BuiltInCategory.OST_StairsRuns, true, true, false)]
    [InlineData(BuiltInCategory.OST_StairsRuns, true, false, true)]
    [InlineData(BuiltInCategory.OST_StairsRuns, false, true, true)]
    [InlineData(BuiltInCategory.OST_Walls, true, true, true)]
    public void Collect_ShadesAnObliqueCutStairWithProjectedOccluders(
        BuiltInCategory category, bool crossesSection, bool edgeOn, bool castsShadow)
    {
        var view = SectionView(900, [0, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        view.ViewCrop = new ViewCropFrame(0, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -5, -1, 5, 5, true);
        double normal = 1 / Math.Sqrt(5);
        var riser = QuadWall(901, [[-3, -1, 0], [-4, 1, 0], [-4, 1, 0.5], [-3, -1, 0.5]],
            [2 * normal, normal, 0], (int)category);
        Assert.Single(riser.Geometry!.Faces).PlaneSurface = true;
        if (crossesSection)
            riser.Geometry.Faces.Add(new GeoFace
            {
                Normal = [0, 0, 1], PlaneSurface = true,
                OuterVertices = [[-1, -1, 8], [1, -1, 8], [1, 1, 8], [-1, 1, 8]],
            });
        var blocker = edgeOn
            ? QuadWall(902, [[-5, -5, -0.1], [0, -5, -0.1], [0, 5, -0.1], [-5, 5, -0.1]], [0, 0, 1],
                (int)BuiltInCategory.OST_Floors)
            : QuadWall(902, [[-1, -5, -5], [-1, 5, -5], [-1, 5, 5], [-1, -5, 5]], [1, 0, 0]);
        Assert.Single(blocker.Geometry!.Faces).PlaneSurface = true;
        var document = Document(view, riser, blocker);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        document.RawData.ViewAmbientFractions = new Dictionary<int, double> { [view.Id] = 0.5 };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        var face = Assert.Single(content.Faces, item => Math.Abs(item.Depth - 3.5 * FeetToMillimetres) < 1e-6);
        Assert.Equal(castsShadow, content.AmbientTones?.ContainsKey(face.Points) == true);
    }

    [Theory]
    [InlineData(-2, -1, false)]
    [InlineData(-2, 0, false)]
    [InlineData(-2, 1, true)]
    public void StairCutRequiresAFaceCrossingTheSectionPlane(double start, double end, bool crosses)
    {
        List<GeoFace> faces =
        [
            new() { OuterVertices = [[start, 0, 0], [end, 1, 0], [end, 0, 0]] },
            new() { OuterVertices = [[2, 0, 0], [2, 1, 0], [2, 0, 1]] },
        ];
        Assert.Equal(crosses, ElevationPrinter.SpansSectionPlane(faces, [1, 0, 0], 0));
    }

    [Fact]
    public void Collect_CutsAtTheViewPlaneInFeet()
    {
        // Two walls five metres apart along X; a section looking -X with its plane at x = 10 ft keeps
        // the west wall and cuts the east one. The plane origin is file feet, like ViewOrigin documents.
        var view = SectionView(900, [10, 0, 5]);
        var document = Document(
            QuadWall(600, [[3, 0, 0], [3, 4, 0], [3, 4, 3], [3, 0, 3]], [1, 0, 0]),
            QuadWall(601, [[20, 0, 0], [20, 4, 0], [20, 4, 3], [20, 0, 3]], [1, 0, 0]),
            view);

        var content = ElevationPrinter.Collect(document, "section", false, view, null);

        // The west wall (x = 3 ft, in front of the 10 ft plane) stays; the east wall is cut away.
        Assert.NotNull(content);
        Assert.Single(content!.Faces);
        Assert.All(content.Faces[0].Points, point => Assert.True(point.X <= 10 * FeetToMillimetres + 1));
    }

    [SkippableFact]
    public void SampleFile_StairSectionShowsTheStair()
    {
        // The stair railing (world y about -13.7..-6.5 m) projects onto content X in that range
        // (the view looks along -X with right axis +Y). A feet-as-millimetres cut plane would drop
        // everything east of x = 40 mm, leaving none of the stair.
        string? path = TestFiles.TryFind("Test_2022.rvt");
        if (path == null) throw new SkipException("Private fixture 'Test_2022.rvt' is not available.");
        var document = RvtDocument.Open(path);
        var view = document.Elements.FirstOrDefault(e =>
            e.CategoryId == (int)BuiltInCategory.OST_Views && e.Name == "Stair Section");
        Assert.NotNull(view);

        var content = ElevationPrinter.Collect(document, "section", true, view, null);

        Assert.NotNull(content);
        Assert.Contains(content!.Edges, edge => Math.Min(edge.X1, edge.X2) < -6000);
    }

    [SkippableFact]
    public void SampleFile_RoofDetailDrawsItsOwnAnnotationCurves()
    {
        // A detail's annotation lines belong to the view itself: the file stores them as curve elements that
        // name the view as owner (OST_InsulationLines and OST_Lines), in model feet on the view plane, and no
        // solid face reaches them. Without this the roof detail printed only its wall and window.
        string? path = TestFiles.TryFind("Test_2022.rvt") ?? TestFiles.TryFind("rac_basic_sample_project.rvt");
        if (path == null) throw new SkipException("Private fixture 'Test_2022.rvt' is not available.");
        var document = RvtDocument.Open(path);
        Element? view = null;
        foreach (var e in document.Elements)
            if (e.CategoryId == (int)BuiltInCategory.OST_Views && e.Name == "Typical Wall Roof Connection") view = e;
        Assert.NotNull(view);

        var content = ElevationPrinter.Collect(document, "section", false, view, null, isDetail: true);

        Assert.NotNull(content);
        Assert.Contains(content!.Edges, edge => edge.CategoryId == (int)BuiltInCategory.OST_InsulationLines);
    }

    [SkippableTheory]
    [InlineData(958303, 428588, -2953.406021, 5830, 5860)]
    [InlineData(771513, 428588, 2953.406021, 5841.83, 5842.03)]
    [InlineData(771513, 428745, -3356.593979, 5853.68, 5853.88)]
    public void SampleFile_FineSectionContinuesWallLayersAtTheSavedCutPair(
        int viewId, int wallId, double layerX, double minCoreY, double maxCoreY)
    {
        const string file = "rac_basic_sample_project.rvt";
        var document = RvtDocument.Open(TestFiles.TryFindRelative(Path.Combine("2022", file)) ?? TestFiles.Find(file));
        var view = Assert.IsType<Element>(document.GetElement(viewId));
        var wall = Assert.IsType<Element>(document.GetElement(wallId));
        var roof = Assert.IsType<Element>(document.GetElement(243274));
        Assert.Equal((2, 1), document.GetElement(wall.TypeId)!.SerializedHostTypeShellLayers);
        Assert.Equal((0, 2), document.GetElement(roof.TypeId)!.SerializedHostTypeShellLayers);
        Assert.Contains(wall.CutOutSteps!, step => step == (977, roof.Id, false));
        bool detail = viewId == 958303;
        (double X0, double Y0, double X1, double Y1)? crop = detail
            ? SheetComposer.CropContentRect(Assert.IsType<ViewCropFrame>(view.ViewCrop)) : null;

        Assert.Contains(Collect().Edges, ReachesCore);
        wall.CutOutSteps = null;
        Assert.DoesNotContain(Collect().Edges, ReachesCore);

        ElevationPrinter.ElevationContent Collect() => Assert.IsType<ElevationPrinter.ElevationContent>(
            ElevationPrinter.Collect(document, "section", planeView: view, isDetail: detail,
                cropWindow: crop, viewportScale: detail ? 10 : 50));

        bool ReachesCore(ElevationPrinter.CollectedEdge edge) =>
            edge.CategoryId == (int)BuiltInCategory.OST_Walls && !edge.IsCut
            && Math.Abs(edge.X1 - layerX) < 0.01 && Math.Abs(edge.X2 - layerX) < 0.01
            && Math.Max(edge.Y1, edge.Y2) > minCoreY && Math.Max(edge.Y1, edge.Y2) < maxCoreY;
    }

    [SkippableFact]
    public void SampleFile_StairSectionIncludesTreadAndRiserMass()
    {
        string? path = TestFiles.TryFind("Test_2022.rvt") ?? TestFiles.TryFind("rac_basic_sample_project.rvt");
        if (path == null) throw new SkipException("Private fixture 'Test_2022.rvt' is not available.");
        var document = RvtDocument.Open(path);
        var view = Assert.Single(document.Elements, e =>
            e.CategoryId == (int)BuiltInCategory.OST_Views && e.Name == "Stair Section");
        var crop = SheetComposer.CropContentRect(Assert.IsType<ViewCropFrame>(view.ViewCrop));
        var content = Assert.IsType<ElevationPrinter.ElevationContent>(
            ElevationPrinter.Collect(document, "section", planeView: view));
        Assert.Contains(content.Edges, edge => edge is
                { IsCut: true, CategoryId: (int)BuiltInCategory.OST_StairsTrisers }
            && Math.Min(edge.X1, edge.X2) >= crop.X0 && Math.Max(edge.X1, edge.X2) <= crop.X1
            && Math.Min(edge.Y1, edge.Y2) >= crop.Y0 && Math.Max(edge.Y1, edge.Y2) <= crop.Y1);
    }

    [Theory]
    [InlineData(3, false, false, false, true)]
    [InlineData(1, false, false, false, false)]
    [InlineData(3, true, false, false, false)]
    [InlineData(3, false, true, false, false)]
    [InlineData(3, false, false, true, true)]
    [InlineData(3, false, true, true, false)]
    public void Collect_PrintsDirectionalWindowLinesOnlyInTheirVisibleView(int detailLevel, bool sideView,
        bool covered, bool section, bool visible)
    {
        const int styleId = 700;
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, detailLevel);
        var window = QuadWall(600, [[9, 0, 0], [9, 4, 0], [9, 4, 3], [9, 0, 3]], [1, 0, 0],
            (int)BuiltInCategory.OST_Windows);
        window.Geometry!.ViewFacingLines = [new([9, 1, 1], [9, 3, 2], sideView ? [0, 1, 0] : [-1, 0, 0],
            styleId, (0, 1))];
        var cover = QuadWall(601, [[9.5, 0, 0], [9.5, 4, 0], [9.5, 4, 3], [9.5, 0, 3]], [1, 0, 0]);
        var document = covered ? Document(view, window, cover) : Document(view, window);
        document.RawData.GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
        {
            [styleId] = (707, -1, 1, 1, 0, 711),
        };
        document.RawData.LinePatterns = new Dictionary<int, (string, List<(double, int)>)>
        {
            [711] = ("Dash", [(0.01, 0), (0.005, 1)]),
        };
        var content = Assert.IsType<ElevationPrinter.ElevationContent>(
            ElevationPrinter.Collect(document, section ? "section" : "east", planeView: view));
        if (!visible)
        {
            Assert.DoesNotContain(content.Edges, edge => edge.ViewLineStyleId == styleId);
            return;
        }
        var line = Assert.Single(content.Edges, edge => edge.ViewLineStyleId == styleId);
        Assert.Equal(FeetToMillimetres, line.X1, 6);
        Assert.Equal(3 * FeetToMillimetres, line.X2, 6);
        var page = new PdfDocument().AddPage(PdfPageSize.A1.Landscape);
        ElevationPrinter.DrawContent(page, content, 50, 10, 10, document: document);
        Assert.Contains("4.32", page.Content);
        Assert.Contains("0 0 0 RG", page.Content);
    }

    [Theory]
    [InlineData(9.5, 1.75, 2.25, false, true)]
    [InlineData(9.5, 1.25, 1.5, false, true)]
    [InlineData(8.5, 1.75, 2.25, false, false)]
    [InlineData(9.5, 1.25, 1.5, true, false)]
    public void Collect_ClipsWindowSymbolSpansBehindOpaqueFurniture(double coverX,
        double coverStart, double coverEnd, bool transparent, bool clipped)
    {
        const int styleId = 700;
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        var window = QuadWall(600, [[9, 0, 0], [9, 4, 0], [9, 4, 3], [9, 0, 3]], [1, 0, 0],
            (int)BuiltInCategory.OST_Windows);
        window.Geometry!.ViewFacingLines = [new([9, 1, 1], [9, 3, 1], [-1, 0, 0], styleId, null)];
        var cover = QuadWall(601, [[coverX, coverStart, 0], [coverX, coverEnd, 0],
            [coverX, coverEnd, 2], [coverX, coverStart, 2]], [1, 0, 0], (int)BuiltInCategory.OST_Furniture);
        var material = new Element { Id = 602, SerializedMaterialTransparency = transparent ? 0.5 : 0 };
        cover.Geometry!.Faces[0].PlaneSurface = true;
        cover.Geometry.Faces[0].RenderStyleId = material.Id;
        var document = Document(view, window, cover, material);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        document.RawData.GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
        {
            [styleId] = (707, -1, 1, 1, 0, 711),
        };
        document.RawData.LinePatterns = new Dictionary<int, (string, List<(double, int)>)>
        {
            [711] = ("Dash", [(0.005, 0), (0.0025, 1)]),
        };
        var content = Assert.IsType<ElevationPrinter.ElevationContent>(
            ElevationPrinter.Collect(document, "section", planeView: view));
        var lines = content.Edges.Where(edge => edge.ViewLineStyleId == styleId).OrderBy(edge => edge.X1).ToArray();
        if (!clipped)
        {
            var line = Assert.Single(lines);
            Assert.Equal(FeetToMillimetres, line.X1, 6);
            Assert.Equal(3 * FeetToMillimetres, line.X2, 6);
            Assert.Null(line.UnclippedViewLine);
            return;
        }

        Assert.Equal(2, lines.Length);
        Assert.Equal(FeetToMillimetres, lines[0].X1, 6);
        Assert.Equal(coverStart * FeetToMillimetres, lines[0].X2, 6);
        Assert.Equal(coverEnd * FeetToMillimetres, lines[1].X1, 6);
        Assert.Equal(3 * FeetToMillimetres, lines[1].X2, 6);
        var page = new PdfDocument().AddPage(PdfPageSize.A1.Landscape);
        ElevationPrinter.DrawContent(page, content, 100, 10, 10, document: document);
        var dashCommands = page.Content.Split('\n').Where(command => command.StartsWith('[')
            && !command.StartsWith("[]", StringComparison.Ordinal)).ToArray();
        Assert.Equal(2, dashCommands.Length);
        Assert.Equal(dashCommands[0].Split(']')[0], dashCommands[1].Split(']')[0]);
        Assert.EndsWith("] 0 d", dashCommands[0]);
        Assert.EndsWith(coverEnd == 2.25 ? "] 10.8 d" : "] 4.32 d", dashCommands[1]);
    }

    [Theory]
    [InlineData(9.5, 1.25, 2.75, false, 2, 1)]
    [InlineData(9.5, 0.25, 0.75, false, 2, 1)]
    [InlineData(9.5, -0.25, 4.25, false, 0, 1.5)] // it also hides the ends of the head and the sill
    [InlineData(8.5, 1.25, 2.75, false, 1, 1)]
    [InlineData(9.5, 0.25, 0.75, true, 1, 1)]
    public void Collect_ClipsWindowJambsAtNearerFurniture(double coverX, double bottom, double top,
        bool transparent, int visibleSpans, double railStart)
    {
        int windowCategory = (int)BuiltInCategory.OST_Windows;
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        var window = QuadWall(600, [[9, 1, 0], [9, 3, 0], [9, 3, 4], [9, 1, 4]], [1, 0, 0], windowCategory);
        var cover = QuadWall(601, [[coverX, 0.5, bottom], [coverX, 1.5, bottom],
            [coverX, 1.5, top], [coverX, 0.5, top]], [1, 0, 0], (int)BuiltInCategory.OST_Furniture);
        var material = new Element { Id = 602, SerializedMaterialTransparency = transparent ? 0.5 : 0 };
        cover.Geometry!.Faces[0].PlaneSurface = true;
        cover.Geometry.Faces[0].RenderStyleId = material.Id;
        var document = Document(view, window, cover, material);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        var content = Assert.IsType<ElevationPrinter.ElevationContent>(
            ElevationPrinter.Collect(document, "section", planeView: view));

        var jambs = content.Edges.Where(edge => edge.CategoryId == windowCategory && edge.X1 == edge.X2).ToArray();
        var rails = content.Edges.Where(edge => edge.CategoryId == windowCategory && edge.Y1 == edge.Y2).ToArray();
        Assert.Equal(2, rails.Length);
        Assert.All(rails, edge =>
        {
            Assert.Equal(railStart * FeetToMillimetres, Math.Min(edge.X1, edge.X2), 6);
            Assert.Equal(3 * FeetToMillimetres, Math.Max(edge.X1, edge.X2), 6);
        });
        var right = Assert.Single(jambs, edge => edge.X1 == 3 * FeetToMillimetres);
        Assert.Equal(0, Math.Min(right.Y1, right.Y2), 6);
        Assert.Equal(4 * FeetToMillimetres, Math.Max(right.Y1, right.Y2), 6);

        var left = jambs.Where(edge => edge.X1 == FeetToMillimetres)
            .Select(edge => (Lo: Math.Min(edge.Y1, edge.Y2), Hi: Math.Max(edge.Y1, edge.Y2)))
            .OrderBy(span => span.Lo).ToArray();
        Assert.Equal(visibleSpans, left.Length);
        if (visibleSpans == 0) return;
        Assert.Equal(0, left[0].Lo, 6);
        Assert.Equal(4 * FeetToMillimetres, left[^1].Hi, 6);
        if (visibleSpans == 2)
        {
            Assert.Equal(bottom * FeetToMillimetres, left[0].Hi, 6);
            Assert.Equal(top * FeetToMillimetres, left[1].Lo, 6);
        }
    }

    [Theory]
    [InlineData(9, true, false, 3)]
    [InlineData(9, true, true, 3)]
    [InlineData(7, false, true, 3)]
    [InlineData(9, true, false, 1.5)]
    [InlineData(9, true, true, 1.5)]
    [InlineData(7, false, true, 1.5)]
    public void Collect_ClipsBothRailEdgesOnlyWhereThePostCoversThem(double postDepth, bool inFront,
        bool separateBaluster, double postCenter)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        int category = (int)BuiltInCategory.OST_StairsRailing;
        const double top = 1 + 3 / FeetToMillimetres;
        var railing = QuadWall(901, [[8, 0, 1], [8, 6, 1], [8, 6, top], [8, 0, top]], [1, 0, 0], category);
        double postLeft = postCenter - 0.1, postRight = postCenter + 0.1;
        var post = QuadWall(902, [[postDepth, postLeft, 0], [postDepth, postRight, 0],
            [postDepth, postRight, 2], [postDepth, postLeft, 2]], [1, 0, 0], (int)BuiltInCategory.OST_StairsRailingBaluster);
        railing.Geometry!.Faces.Add(post.Geometry!.Faces[0]);
        var document = separateBaluster ? Document(railing, post) : Document(railing);

        var content = Assert.IsType<ElevationPrinter.ElevationContent>(ElevationPrinter.Collect(
            document, "section", planeView: view, isDetail: true, viewportScale: 20));

        foreach (double height in new[] { 1, top })
        {
            var spans = content.Edges.Where(edge => edge.CategoryId == category
                    && Math.Abs(edge.Y1 - height * FeetToMillimetres) < 1e-6 && Math.Abs(edge.Y2 - edge.Y1) < 1e-6)
                .Select(edge => (Lo: Math.Min(edge.X1, edge.X2), Hi: Math.Max(edge.X1, edge.X2)))
                .OrderBy(span => span.Lo).ToArray();
            if (inFront)
            {
                Assert.Equal(2, spans.Length);
                Assert.Equal(0, spans[0].Lo, 6);
                Assert.Equal(postLeft * FeetToMillimetres, spans[0].Hi, 6);
                Assert.Equal(postRight * FeetToMillimetres, spans[1].Lo, 6);
                Assert.Equal(6 * FeetToMillimetres, spans[1].Hi, 6);
            }
            else
            {
                var span = Assert.Single(spans);
                Assert.Equal(0, span.Lo, 6);
                Assert.Equal(6 * FeetToMillimetres, span.Hi, 6);
            }
        }
    }

    [Theory]
    [InlineData(BuiltInCategory.OST_StairsRailing, true)]
    [InlineData(BuiltInCategory.OST_GenericModel, false)]
    public void Collect_OutlinesARailBentAlongACurve(BuiltInCategory railCategory, bool outlined)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        const double bottom = 1, top = bottom + 10 / FeetToMillimetres, step = 0.3;
        var faces = new List<GeoFace>();
        for (int i = 0; i < 20; i++)
        {
            double from = i * step, to = (i + 1) * step;
            Facet([8, from, bottom], [8, to, bottom], [8, to, top], [8, from, top]);
            // The mesh of a surface of revolution also holds facets with no area, along the sides of the others.
            Facet([8, from, bottom], [8, from, bottom], [8, to, bottom + 1e-12], [8, to, bottom + 1e-12]);
        }
        var rail = new Element
        {
            Id = 901, CategoryId = (int)railCategory,
            Geometry = new()
            {
                Faces = faces,
                MeshNodes = [new GeometryNode(5, 0,
                    [new BrFace { Marker = 1, SurfaceKind = SurfaceKind.Revolved, Loops = [] }], 1)],
            },
        };

        var content = ElevationPrinter.Collect(Document(rail), "section", planeView: view, isDetail: true,
            viewportScale: 20);

        var edges = content?.Edges.Where(edge => edge.CategoryId == (int)railCategory).ToArray() ?? [];
        if (!outlined)
        {
            Assert.Empty(edges);
            return;
        }
        foreach (double height in new[] { bottom, top })
        {
            var along = edges.Where(edge => Math.Abs(edge.Y1 - height * FeetToMillimetres) < 0.01
                && Math.Abs(edge.Y2 - edge.Y1) < 0.01).ToArray();
            Assert.Equal(20 * step * FeetToMillimetres, along.Sum(edge => Math.Abs(edge.X2 - edge.X1)), 3);
        }
        // No line crosses the rail at the joints of its facets.
        Assert.All(edges.Where(edge => Math.Abs(edge.X2 - edge.X1) < 0.01), edge => Assert.True(
            Math.Abs(edge.X1) < 0.01 || Math.Abs(edge.X1 - 20 * step * FeetToMillimetres) < 0.01));

        void Facet(params double[][] corners) => faces.Add(new()
        {
            Normal = [1, 0, 0], GeometryNode = 5, MeshMarker = 1, OuterVertices = [.. corners],
        });
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Collect_CutsTheOutlineOfABentRail(bool detailWindow, bool farClipLine)
    {
        const double bottom = 1, top = bottom + 10 / FeetToMillimetres, step = 0.3, cut = 3.2;
        // The rail recedes a foot for every three along the page, so the far bound crosses it at the same place the side
        // of the detail window does.
        var view = detailWindow ? SectionView(900, [10, 0, 0]) : FarClippedView(2 + cut / 3, farClipLine);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        var faces = new List<GeoFace>();
        for (int i = 0; i < 20; i++)
        {
            double from = i * step, to = (i + 1) * step;
            Facet((from, bottom), (to, bottom), (to, top));
            Facet((from, bottom), (to, top), (from, top));
        }
        var rail = new Element
        {
            Id = 901, CategoryId = (int)BuiltInCategory.OST_StairsRailing,
            Geometry = new()
            {
                Faces = faces,
                MeshNodes = [new GeometryNode(5, 0,
                    [new BrFace { Marker = 1, SurfaceKind = SurfaceKind.Revolved, Loops = [] }], 1)],
            },
        };

        var content = ElevationPrinter.Collect(Document(rail), "section", planeView: view, isDetail: true,
            viewportScale: 20, window: detailWindow ? (2 * cut * FeetToMillimetres, 2000) : null)!;

        foreach (double height in new[] { bottom, top })
            Assert.Equal(cut * FeetToMillimetres, content.Edges.Where(edge => Math.Abs(edge.Y1 - height * FeetToMillimetres) < 0.01
                && Math.Abs(edge.Y2 - edge.Y1) < 0.01).Sum(edge => Math.Abs(edge.X2 - edge.X1)), 3);
        Assert.Equal(detailWindow || farClipLine, content.Edges.Any(edge =>
            Math.Abs(edge.X1 - cut * FeetToMillimetres) < 0.01 && Math.Abs(edge.X2 - edge.X1) < 0.01));

        void Facet(params (double Along, double Height)[] corners) => faces.Add(new()
        {
            Normal = [0.9486832980505138, 0.31622776601683794, 0], GeometryNode = 5, MeshMarker = 1,
            OuterVertices = [.. corners.Select(corner => new[] { 8 - corner.Along / 3, corner.Along, corner.Height })],
        });
    }

    [Theory]
    [InlineData(8, true)]
    [InlineData(8.5, false)]
    [InlineData(8.5, true, true)]
    public void Collect_ProjectsBothEdgesOfTheNestedRoundBaluster(double depth, bool continuousTube, bool hidden = false)
    {
        const int category = (int)BuiltInCategory.OST_StairsRailing;
        const double center = 3, radius = 0.25;
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        var rail = QuadWall(901, [[8, 0, 1], [8, 6, 1], [8, 6, 1.25], [8, 0, 1.25]], [1, 0, 0], category);
        rail.SerializedBaseRailingSymbolId = 902;
        double[] identity = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0];
        var body = rail.Geometry!;
        body.Instances = [new GeoInstance { SymbolId = 902, Transform = identity }];
        body.MeshNodes =
        [
            new GeometryNode(1, 0, [Half(19, 0), Half(20, Math.PI)], 4,
                [1, 0, 0, 0, 1, 0, 0, 0, 1, depth, center, 0]),
        ];
        for (int i = 0; i < 8; i++)
        {
            double angle = Math.PI * (i + 0.5) / 4;
            body.Faces.Add(new GeoFace
            {
                OuterVertices = [Point(i, 0), Point(i + 1, 0), Point(i + 1, 3), Point(i, 3)],
                Normal = [Math.Cos(angle), Math.Sin(angle), 0], GeometryNode = 1, MeshMarker = i < 4 ? 19u : 20u,
                GInfoFlags = hidden ? 0x000882E4u : null,
            });
        }
        var symbol = new Element
        {
            Id = 902, NativeRecordClass = 492, SerializedOwningElementId = rail.Id,
            CategoryId = (int)BuiltInCategory.OST_StairsRailingBaluster,
            Geometry = new GeometryData { Faces = [.. body.Faces] },
        };

        var content = ElevationPrinter.Collect(Document(view, rail, symbol), "section", planeView: view)!;

        double[] sides = content.Edges
            .Where(edge => edge.CategoryId == category && Math.Abs(edge.X1 - edge.X2) < 1e-6
                && Math.Abs(edge.Y1 - edge.Y2) > 2.5 * FeetToMillimetres)
            .Select(edge => Math.Round(edge.X1 / FeetToMillimetres, 6)).Order().ToArray();
        Assert.Equal(hidden ? [] : [center - radius, center + radius], sides);
        var spans = content.Edges.Where(edge => edge.CategoryId == category
                && Math.Abs(edge.Y1 - FeetToMillimetres) < 1e-6 && Math.Abs(edge.Y1 - edge.Y2) < 1e-6)
            .Select(edge => (Math.Round(Math.Min(edge.X1, edge.X2) / FeetToMillimetres, 6),
                Math.Round(Math.Max(edge.X1, edge.X2) / FeetToMillimetres, 6))).Order().ToArray();
        Assert.Equal(continuousTube ? [(0d, 6d)] : [(0d, center - radius), (center + radius, 6d)], spans);

        double[] Point(int index, double z) =>
            [depth + radius * Math.Cos(Math.PI * index / 4), center + radius * Math.Sin(Math.PI * index / 4), z];

        static BrFace Half(int marker, double phase) => new()
        {
            Marker = marker, SurfaceKind = SurfaceKind.Cylinder, Loops = [],
            Cylinder = new CylinderSurface
            {
                Radius = radius, Origin = [0, 0, 0], Axis = [0, 0, 1], Ref = [1, 0, 0], UScale = radius,
                AngleLo = phase, AngleHi = phase + Math.PI, HeightLo = 0, HeightHi = 3, Outer = true,
            },
        };
    }

    [Fact]
    public void Collect_KeepsOneOfTwoCoincidentRailingBars()
    {
        // A railing and its nested symbol repeat each bar a few millimetres apart. The copies project almost onto
        // one line (1 mm here), so the exact-key dedupe keeps both and the sheet inks the bar twice; with the copy
        // nearest the viewer the echo pass reduces them to one bar.
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        int category = (int)BuiltInCategory.OST_StairsRailing;
        var far = QuadWall(901, [[8, 0, 1], [8, 6, 1], [8, 6, 1.1], [8, 0, 1.1]], [1, 0, 0], category);
        var near = QuadWall(902, [[8.01, 0, 1.003], [8.01, 6, 1.003], [8.01, 6, 1.103], [8.01, 0, 1.103]],
            [1, 0, 0], category);
        var document = Document(far, near);

        var content = Assert.IsType<ElevationPrinter.ElevationContent>(ElevationPrinter.Collect(
            document, "section", planeView: view, isDetail: true, viewportScale: 20));

        var bars = content.Edges.Where(edge => edge.CategoryId == category
            && Math.Abs(edge.Y1 - edge.Y2) < 1e-6).ToArray();
        // One bottom edge and one top edge: the 1 mm echo is not inked as a second bar.
        Assert.True(bars.Length == 2,
            $"the bar inks once per edge, drew {string.Join(" | ", bars.Select(edge => $"{edge.Y1:F1}@{edge.MidDepth:F0}"))}");
    }

    [Theory]
    [InlineData(BuiltInCategory.OST_StairsRailing, -2, false, true)]
    [InlineData(BuiltInCategory.OST_StairsRailing, -2, true, true)]
    [InlineData(BuiltInCategory.OST_StairsRailing, -4, true, false)]
    [InlineData(BuiltInCategory.OST_StairsRailing, -6, false, false)]
    [InlineData(BuiltInCategory.OST_CurtainWallMullions, -2, true, true)]
    [InlineData(BuiltInCategory.OST_CurtainWallMullions, -4, false, false)]
    public void Collect_KeepsVisibleVerticalProfileSpansInOpaqueDetail(BuiltInCategory profile, double coverX,
        bool repeatNearFace, bool split)
    {
        var view = SectionView(900, [0, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 10);
        int category = (int)profile;
        int duplicateCategory = profile == BuiltInCategory.OST_StairsRailing
            ? (int)BuiltInCategory.OST_StairsRailingBaluster : category;
        Element Profile(int id, double x, int category) => QuadWall(id,
            [[x, 0, 0], [x, 1, 0], [x, 1, 6], [x, 0, 6]], [1, 0, 0], category);
        var far = Profile(901, -5, category);
        var near = Profile(902, -3, category);
        var cover = QuadWall(903, [[coverX, -1, 2], [coverX, 2, 2], [coverX, 2, 4], [coverX, -1, 4]],
            [1, 0, 0], (int)BuiltInCategory.OST_Floors);
        cover.Geometry!.Faces[0].PlaneSurface = true;
        var duplicate = Profile(904, -3, duplicateCategory);
        var document = repeatNearFace ? Document(view, far, near, cover, duplicate) : Document(view, far, near, cover);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };

        var content = Assert.IsType<ElevationPrinter.ElevationContent>(ElevationPrinter.Collect(
            document, "section", planeView: view, isDetail: true, viewportScale: 10,
            cropWindow: (-2 * FeetToMillimetres, -FeetToMillimetres, 3 * FeetToMillimetres, 7 * FeetToMillimetres)));

        foreach (double x in new[] { 0, FeetToMillimetres })
        {
            var spans = content.Edges.Where(edge => (edge.CategoryId == category || edge.CategoryId == duplicateCategory)
                && Math.Abs(edge.X1 - x) < 1e-6 && Math.Abs(edge.X2 - x) < 1e-6)
                .Select(edge => (Lo: Math.Min(edge.Y1, edge.Y2), Hi: Math.Max(edge.Y1, edge.Y2), edge.MidDepth))
                .OrderBy(span => span.Lo).ToArray();
            var expected = split ? new[] { (0, 2), (4, 6) } : new[] { (0, 6) };
            Assert.Equal(expected.Length, spans.Length);
            for (int i = 0; i < spans.Length; i++)
            {
                Assert.Equal(expected[i].Item1 * FeetToMillimetres, spans[i].Lo, 6);
                Assert.Equal(expected[i].Item2 * FeetToMillimetres, spans[i].Hi, 6);
                Assert.Equal(3 * FeetToMillimetres, spans[i].MidDepth, 6);
            }
        }
    }

    [Fact]
    public void Collect_ClipsADoorJambOnlyWhereTheNearRailingCoversIt()
    {
        var view = new Element
        {
            Id = 900, ViewOrigin = [0, 0, 0], ViewDirection = [0, 1, 0],
            ViewHorizontalDirection = [1, 0, 0], ViewVerticalDirection = [0, 0, 1],
        };
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 50);
        int railCategory = (int)BuiltInCategory.OST_StairsRailing;
        var jamb = QuadWall(100, [[0, 3, 0], [2, 3, 0], [2, 3, 4], [0, 3, 4]], [0, -1, 0], (int)BuiltInCategory.OST_Doors);
        var nearRail = QuadWall(101, [[-1, 1, 1.75], [3, 1, 1.75], [3, 1, 2.25], [-1, 1, 2.25]],
            [0, -1, 0], railCategory);
        var farRail = QuadWall(102, [[-1, 4, 0.5], [3, 4, 0.5], [3, 4, 1], [-1, 4, 1]],
            [0, -1, 0], railCategory);

        var content = ElevationPrinter.Collect(Document(view, jamb, nearRail, farRail), "section", planeView: view)!;
        var leftJamb = content.Edges.Where(edge => edge.CategoryId == jamb.CategoryId && edge.X1 == 0 && edge.X2 == 0)
            .Select(edge => (Start: Math.Min(edge.Y1, edge.Y2), End: Math.Max(edge.Y1, edge.Y2)))
            .OrderBy(span => span.Start).ToArray();

        Assert.Equal(2, leftJamb.Length);
        Assert.Equal(0, leftJamb[0].Start, 6);
        Assert.Equal(1.75 * FeetToMillimetres, leftJamb[0].End, 6);
        Assert.Equal(2.25 * FeetToMillimetres, leftJamb[1].Start, 6);
        Assert.Equal(4 * FeetToMillimetres, leftJamb[1].End, 6);
    }

    [SkippableFact]
    public void SampleFile_UsesThePlacedOpeningLinesInTheLongitudinalSection()
    {
        string path = TestFiles.TryFind("Test_2022.rvt") ?? TestFiles.Find("rac_basic_sample_project.rvt");
        var document = RvtDocument.Open(path);
        var view = Assert.Single(document.Elements, element =>
            element.CategoryId == (int)BuiltInCategory.OST_Views && element.Name == "Longitudinal Section");
        var content = Assert.IsType<ElevationPrinter.ElevationContent>(
            ElevationPrinter.Collect(document, "section", planeView: view));

        var categories = content.Edges.Where(edge => edge.ViewLineStyleId > 0
            && Math.Abs(edge.X2 - edge.X1) > 10 && Math.Abs(edge.Y2 - edge.Y1) > 10
            && document.RawData.GraphicsStylePens?.TryGetValue(edge.ViewLineStyleId, out var pen) == true
            && LinePatterns.TryGetPatternDashes(document, pen.LinePatternId, out _))
            .Select(edge => edge.CategoryId).ToHashSet();
        Assert.Contains((int)BuiltInCategory.OST_Windows, categories);
        Assert.Contains((int)BuiltInCategory.OST_Doors, categories);
    }

    [SkippableFact]
    public void SampleFile_UsesThePlacedWindowOpeningLinesOnTheWestElevation()
    {
        string path = TestFiles.TryFind("Test_2022.rvt") ?? TestFiles.Find("rac_basic_sample_project.rvt");
        var document = RvtDocument.Open(path);
        var view = Assert.Single(document.Elements, element =>
            element.CategoryId == (int)BuiltInCategory.OST_Views && element.Name == "West");
        var content = Assert.IsType<ElevationPrinter.ElevationContent>(
            ElevationPrinter.Collect(document, "west", planeView: view));

        Assert.Contains(content.Edges, edge => edge.CategoryId == (int)BuiltInCategory.OST_Windows
            && edge.ViewLineStyleId > 0 && Math.Abs(edge.X2 - edge.X1) > 10 && Math.Abs(edge.Y2 - edge.Y1) > 10
            && document.RawData.GraphicsStylePens?.TryGetValue(edge.ViewLineStyleId, out var pen) == true
            && LinePatterns.TryGetPatternDashes(document, pen.LinePatternId, out _));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Collect_LeavesTheNativeWindowFrameOpeningClear(bool opening)
    {
        var view = SectionView(900, [10, 0, 0]);
        var frame = QuadWall(600, [[9, 0, 0], [9, 4, 0], [9, 4, 4], [9, 0, 4]], [1, 0, 0],
            (int)BuiltInCategory.OST_Windows);
        var face = Assert.Single(frame.Geometry!.Faces);
        face.PlaneSurface = true;
        if (opening)
            face.InnerVertices = [[[9, 1, 1], [9, 3, 1], [9, 3, 3], [9, 1, 3]]];
        var behind = QuadWall(601, [[8, 1.25, 1.25], [8, 2.75, 1.25], [8, 2.75, 2.75], [8, 1.25, 2.75]], [1, 0, 0]);
        var content = Assert.IsType<ElevationPrinter.ElevationContent>(
            ElevationPrinter.Collect(Document(view, behind, frame), "east", planeView: view));

        Assert.Equal(opening, content.Edges.Any(edge => edge.CategoryId == behind.CategoryId));
        var page = new PdfDocument().AddPage(PdfPageSize.A1.Landscape);
        ElevationPrinter.DrawContent(page, content, 100, 10, 10);
        Assert.Equal(opening, content.FaceOpenings != null);
        Assert.Equal(opening ? 3 : 2, CountOccurrences(page.Content, "h "));
    }

    [Theory]
    [InlineData((int)BuiltInCategory.OST_StairsRailing, true, 9.7, 6, 4)]
    [InlineData((int)BuiltInCategory.OST_StairsRailing, false, 8.5, 4, 8)]
    [InlineData((int)BuiltInCategory.OST_StairsRailing, true, 8.5, 4, 8)]
    [InlineData((int)BuiltInCategory.OST_Walls, true, 8.5, 4, 8)]
    [InlineData((int)BuiltInCategory.OST_Windows, true, 8.5, 4, 8)]
    [InlineData((int)BuiltInCategory.OST_Doors, true, 8.5, 4, 8)]
    public void Collect_KeepsCoincidentEdgesUntilTheirDepthIsTested(int category, bool farFirst, double plantDepth,
        int edgeCount, double horizontalLength)
    {
        var view = SectionView(900, [10, 0, 0]);
        var near = Component(601, 9);
        var far = Component(602, 8);
        var plant = QuadWall(603, [[plantDepth, 1, 0.5], [plantDepth, 3, 0.5], [plantDepth, 3, 2], [plantDepth, 1, 2]],
            [1, 0, 0], (int)BuiltInCategory.OST_Planting);
        var doc = farFirst ? Document(view, far, near, plant) : Document(view, near, far, plant);

        var content = ElevationPrinter.Collect(doc,
            category == (int)BuiltInCategory.OST_StairsRailing ? "section" : "east", planeView: view)!;
        var edges = content.Edges.Where(edge => edge.CategoryId == category).ToList();
        Assert.Equal(edgeCount, edges.Count);
        Assert.All(edges, edge => Assert.Equal(-9.2 * FeetToMillimetres, edge.MidDepth, 6));
        Assert.Equal(horizontalLength * FeetToMillimetres,
            edges.Where(edge => edge.Y1 == edge.Y2).Sum(edge => Math.Abs(edge.X2 - edge.X1)), 6);

        Element Component(int id, double x)
        {
            var element = QuadWall(id, [[x, 0, 1], [x, 4, 1], [x, 4, 1.5], [x, 0, 1.5]], [-1, 0, 0], category);
            element.Geometry!.Faces.Add(new GeoFace
            {
                OuterVertices = [[x + 0.2, 0, 1], [x + 0.2, 0, 1.5], [x + 0.2, 4, 1.5], [x + 0.2, 4, 1]],
                Normal = [1, 0, 0],
            });
            return element;
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Collect_UsesTheSavedPaintRegionForTheWallPattern(bool patterns)
    {
        var view = SectionView(900, [0, 0, 0]);
        var wall = QuadWall(902, [[-4, 0, 0], [-4, 4, 0], [-4, 4, 3], [-4, 0, 3]], [1, 0, 0]);
        var face = wall.Geometry!.Faces[0];
        face.PlaneSurface = true;
        face.RenderStyleId = 199;
        face.SurfaceRegions =
        [
            new(198, [[-4, 2, 0], [-4, 4, 0], [-4, 4, 3], [-4, 2, 3]],
                [[[-4, 2.5, 1], [-4, 3, 1], [-4, 3, 2], [-4, 2.5, 2]]]),
        ];
        var document = Document(view, wall);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        if (patterns) document.RawData.OpaqueViewsWithSurfacePatterns = new HashSet<int> { view.Id };
        var grid = new TfBlockDeserializer.PatternGrid(Math.PI / 2, 0, 0, 0, 0.01, [], Target: 0, Orientation: 0);
        document.RawData.MaterialPatterns = new Dictionary<int, (int, int, int?)>
            { [198] = (-1, 201, 0), [199] = (-1, -1, null) };
        document.RawData.FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
            { [201] = ("Vertical", [grid]) };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        var projected = Assert.Single(content.Faces);
        if (patterns)
        {
            var hatches = Assert.IsType<ElevationPrinter.SurfaceHatches>(content.Hatch);
            var (owner, regions) = Assert.Single(hatches.Regions!);
            Assert.Same(projected.Points, owner);
            Assert.Empty(hatches.Faces);
            var region = Assert.Single(regions);
            Assert.Same(grid, region.Grid);
            Assert.Single(region.Holes);
            Assert.Equal(2 * FeetToMillimetres, region.Outer.Min(point => point.X), 6);
            Assert.Equal(4 * FeetToMillimetres, region.Outer.Max(point => point.X), 6);
        }
        else
        {
            Assert.Null(content.Hatch);
        }
    }

    [SkippableFact]
    public void SampleFile_MainStairDetailKeepsBothSidesOfTheFixtureCable()
    {
        string? path = TestFiles.TryFind("Test_2022.rvt") ?? TestFiles.TryFind("rac_basic_sample_project.rvt");
        if (path == null) throw new SkipException("The architectural sample RVT is not available.");
        var document = RvtDocument.Open(path);
        var view = Assert.Single(document.Elements, element =>
            element.CategoryId == (int)BuiltInCategory.OST_Views && element.Name == "Main Stair Detail");
        var content = Assert.IsType<ElevationPrinter.ElevationContent>(
            ElevationPrinter.Collect(document, "section", planeView: view, viewportScale: 20));

        // The near roof and the fixture body delimit the two visible edges of the cable.
        var sides = content.Edges.Where(edge => edge.CategoryId == (int)BuiltInCategory.OST_LightingFixtures
            && edge.X1 is > 1821 and < 1827 && Math.Abs(edge.X1 - edge.X2) < 0.01
            && Math.Abs(edge.Y1 - edge.Y2) > 500).OrderBy(edge => edge.X1).ToArray();
        Assert.Equal(new[] { 1822.2935, 1825.2935 }, sides.Select(edge => Math.Round(edge.X1, 4)));
        Assert.All(sides, side =>
        {
            Assert.Equal(2100.8543, Math.Min(side.Y1, side.Y2), 4);
            Assert.Equal(2700.0, Math.Max(side.Y1, side.Y2), 4);
        });
    }

    [SkippableFact]
    public void SampleFile_BuildingSectionKeepsTheRuledChairArmAtItsOwnDepth()
    {
        string? path = TestFiles.TryFind("Test_2022.rvt") ?? TestFiles.TryFind("rac_basic_sample_project.rvt");
        if (path == null) throw new SkipException("The architectural sample RVT is not available.");
        var document = RvtDocument.Open(path);
        var view = Assert.Single(document.Elements, element =>
            element.CategoryId == (int)BuiltInCategory.OST_Views && element.Name == "Building Section");
        var section = Assert.IsType<ElevationPrinter.ElevationContent>(
            ElevationPrinter.Collect(document, "section", planeView: view, viewportScale: 100));

        const double armX = 8201.85074, armY = -70.17562;
        Assert.NotNull(section.SectionBands);
        var band = Assert.Single(section.SectionBands, band => band.Left <= armX && armX < band.Right);
        Assert.Contains(band.Content.Edges, edge =>
            edge.CategoryId == (int)BuiltInCategory.OST_Furniture && !edge.IsCut
            && Math.Abs(Math.Min(edge.X1, edge.X2) - armX) < 0.01
            && (Math.Abs(edge.Y1 - armY) < 0.01 || Math.Abs(edge.Y2 - armY) < 0.01)
            && edge.EdgeDepth is { } depth
            && Math.Abs(depth.At(edge.X1, edge.Y1) - depth.At(edge.X2, edge.Y2)) > 1);

        // This seam joins two saved surfaces on the backrest. A warped facet partly covers it.
        const double seamX = 8661.59398, seamBottom = -34.15440, seamTop = 171.08790;
        var seamBand = Assert.Single(section.SectionBands, band => band.Left <= seamX && seamX < band.Right);
        Assert.Contains(seamBand.Content.Edges, edge =>
            edge.CategoryId == (int)BuiltInCategory.OST_Furniture && !edge.IsCut
            && Math.Abs(edge.X1 - seamX) < 0.01 && Math.Abs(edge.X2 - seamX) < 0.01
            && Math.Abs(Math.Min(edge.Y1, edge.Y2) - seamBottom) < 0.01
            && Math.Abs(Math.Max(edge.Y1, edge.Y2) - seamTop) < 0.01);

        // The nearby diagonal joins facets of one surface. Its upper span is an internal joint.
        Assert.DoesNotContain(seamBand.Content.Edges, edge =>
            edge.CategoryId == (int)BuiltInCategory.OST_Furniture
            && Math.Abs(Math.Min(edge.X1, edge.X2) - 8577.57861) < 0.01
            && Math.Abs(Math.Max(edge.Y1, edge.Y2) - 169.51929) < 0.01
            && Math.Min(edge.Y1, edge.Y2) < -28.5);
    }

    [SkippableFact]
    public void SampleFile_OverviewSectionsKeepWholeAppliancesAndPrintTheirOpenings()
    {
        string? path = TestFiles.TryFind("Test_2022.rvt") ?? TestFiles.TryFind("rac_basic_sample_project.rvt");
        if (path == null) throw new SkipException("The architectural sample RVT is not available.");
        var document = RvtDocument.Open(path);
        ElevationPrinter.ElevationContent Collect(string name)
        {
            var view = Assert.Single(document.Elements, element =>
                element.CategoryId == (int)BuiltInCategory.OST_Views && element.Name == name);
            return Assert.IsType<ElevationPrinter.ElevationContent>(
                ElevationPrinter.Collect(document, "section", planeView: view, viewportScale: 100));
        }

        // The range hood projects below the enclosure by 5 mm. The rest is behind its front face.
        const int equipment = (int)BuiltInCategory.OST_SpecialityEquipment;
        var hood = Collect("Building Section").Edges.Where(edge => edge.CategoryId == equipment
            && Math.Min(edge.X1, edge.X2) >= 2414.59 && Math.Max(edge.X1, edge.X2) <= 2816.60
            && Math.Min(edge.Y1, edge.Y2) >= 1944.99 && Math.Max(edge.Y1, edge.Y2) <= 2251.89).ToArray();
        // The lines of the controls under the lip are not counted.
        Assert.Equal(3, hood.Length);
        Assert.All(hood, edge => Assert.False(edge.IsCut));
        Assert.Equal(1950, hood.Max(edge => Math.Max(edge.Y1, edge.Y2)), 4);
        Assert.Contains(hood, edge => Math.Abs(edge.Y1 - 1945) < 0.001 && Math.Abs(edge.Y2 - 1945) < 0.001
            && Math.Abs(Math.Abs(edge.X1 - edge.X2) - 402) < 0.001);

        // The three vents are saved opening loops on the dryer's visible side.
        var laundry = Collect("Longitudinal Section");
        foreach (double height in new[] { 196.625, 247.425, 399.6, 450.4, 602.575, 653.375 })
            Assert.Contains(laundry.Edges, edge => edge.CategoryId == equipment && !edge.IsCut
                && Math.Abs(Math.Min(edge.X1, edge.X2) - 7836.93152) < 0.001
                && Math.Abs(Math.Max(edge.X1, edge.X2) - 8216.93152) < 0.001
                && Math.Abs(edge.Y1 - height) < 0.001 && Math.Abs(edge.Y2 - height) < 0.001);
    }

    [SkippableFact]
    public void SampleFile_MainStairDetailPrintsVisibleSillUpToTheWall()
    {
        string? path = TestFiles.TryFind("Test_2022.rvt") ?? TestFiles.TryFind("rac_basic_sample_project.rvt");
        if (path == null) throw new SkipException("The architectural sample RVT is not available.");
        var document = RvtDocument.Open(path);
        var view = Assert.Single(document.Elements, element =>
            element.CategoryId == (int)BuiltInCategory.OST_Views && element.Name == "Main Stair Detail");
        var content = Assert.IsType<ElevationPrinter.ElevationContent>(
            ElevationPrinter.Collect(document, "section", planeView: view, viewportScale: 20));

        // Revit shows 30 mm of the 92 mm sill on this side of the wall.
        const double sillStart = 2768.40602, wallEdge = 2798.40602, sillHeight = 3005;
        var sill = Assert.Single(content.Edges, edge =>
            edge.CategoryId == (int)BuiltInCategory.OST_Windows && !edge.IsCut
            && Math.Abs(edge.Y1 - sillHeight) < 0.001 && Math.Abs(edge.Y2 - sillHeight) < 0.001
            && Math.Abs(Math.Min(edge.X1, edge.X2) - sillStart) < 0.001);
        Assert.Equal(wallEdge, Math.Max(sill.X1, sill.X2), 4);
    }

    [SkippableFact]
    public void SampleFile_MainStairDetailClipsTheWindowBehindItsHostWall()
    {
        string? path = TestFiles.TryFind("Test_2022.rvt") ?? TestFiles.TryFind("rac_basic_sample_project.rvt");
        if (path == null) throw new SkipException("The architectural sample RVT is not available.");
        var document = RvtDocument.Open(path);
        var view = Assert.Single(document.Elements, element =>
            element.CategoryId == (int)BuiltInCategory.OST_Views && element.Name == "Main Stair Detail");
        // Match the collection used when this stair detail is placed on A105.
        ElevationPrinter.ElevationContent Collect() => Assert.IsType<ElevationPrinter.ElevationContent>(
            ElevationPrinter.Collect(document, "section", planeView: view, viewportScale: 20));

        // The native control exposes this jamb only when the host wall is hidden.
        const double jambX = -3323.59398;
        bool IsLongJamb(ElevationPrinter.CollectedEdge edge) =>
            edge.CategoryId == (int)BuiltInCategory.OST_Windows
            && Math.Abs(edge.X1 - jambX) < 0.01 && Math.Abs(edge.X2 - jambX) < 0.01
            && Math.Abs(edge.Y1 - edge.Y2) > 1000;

        Assert.DoesNotContain(Collect().Edges, IsLongJamb);

        var hidden = document.RawData.ViewHiddenElements?.ToDictionary(pair => pair.Key, pair => pair.Value) ?? [];
        hidden[view.Id] = [.. (hidden.GetValueOrDefault(view.Id) ?? []), 428745];
        document.RawData.ViewHiddenElements = hidden;
        Assert.Contains(Collect().Edges, IsLongJamb);
    }

    [SkippableFact]
    public void SampleFile_StairSectionMasksBackingAcrossSplitWallCut()
    {
        string? path = TestFiles.TryFind("Test_2022.rvt") ?? TestFiles.TryFind("rac_basic_sample_project.rvt");
        if (path == null) throw new SkipException("The architectural sample RVT is not available.");
        var document = RvtDocument.Open(path);
        var view = Assert.Single(document.Elements, e =>
            e.CategoryId == (int)BuiltInCategory.OST_Views && e.Name == "Stair Section");
        var section = Assert.IsType<ElevationPrinter.ElevationContent>(
            ElevationPrinter.Collect(document, "section", planeView: view, viewportScale: 50));

        const double wallX = -3300;
        bool Covers(List<(double X, double Y)> ring, double height) =>
            ElevationPrinter.ClipToWindow(ring, wallX - 1, wallX + 1, height - 1, height + 1).Count >= 3;

        var masks = Assert.IsAssignableFrom<IReadOnlyList<List<(double X, double Y)>>>(section.DetailCutFaces);
        Assert.Contains(masks, ring => Covers(ring, 2750));
        Assert.Contains(masks, ring => Covers(ring, 5810));
        Assert.DoesNotContain(masks, ring => Covers(ring, 4800));
        Assert.DoesNotContain(section.Edges, edge => edge.CategoryId == (int)BuiltInCategory.OST_Ceilings
            && !edge.IsCut && Math.Abs(edge.Y1 - 2750) < 0.01 && Math.Abs(edge.Y2 - 2750) < 0.01
            && Math.Min(edge.X1, edge.X2) < wallX && Math.Max(edge.X1, edge.X2) > wallX);
    }

    [SkippableFact]
    public void SampleFile_StairSectionShadesTheFinishedStructuralWallEndFromTerrain()
    {
        string? path = TestFiles.TryFind("Test_2022.rvt") ?? TestFiles.TryFind("rac_basic_sample_project.rvt");
        if (path == null) throw new SkipException("The architectural sample RVT is not available.");
        var document = RvtDocument.Open(path);
        var view = Assert.Single(document.Elements, e =>
            e.CategoryId == (int)BuiltInCategory.OST_Views && e.Name == "Stair Section");
        var wall = document.GetElement(628523);
        var finish = Assert.Single(wall!.Geometry!.Faces, face => face.Normal[0] > 0.9999);
        var vertices = finish.OuterVertices!;
        double left = vertices.Min(p => p[1]) * FeetToMillimetres;
        double right = vertices.Max(p => p[1]) * FeetToMillimetres;
        double bottom = vertices.Min(p => p[2]) * FeetToMillimetres;
        double top = vertices.Max(p => p[2]) * FeetToMillimetres;

        var section = Assert.IsType<ElevationPrinter.ElevationContent>(
            ElevationPrinter.Collect(document, "section", planeView: view, viewportScale: 50));
        Assert.NotNull(section.AmbientTones);
        var patch = Assert.Single(section.AmbientTones.Values, shade =>
            Math.Abs(shade.X0 - left) < 0.01 && Math.Abs(shade.X1 - right) < 0.01
            && Math.Abs(shade.Y0 - bottom) < 0.01 && Math.Abs(shade.Y1 - top) < 0.01);
        // The floor obscures the upper texture samples. Check the exposed band below it.
        int bottomRow = (patch.Image.Height - 1) * patch.Image.Width * 3;
        Assert.All(patch.Image.Rgb[bottomRow..], tone => Assert.InRange(tone, (byte)238, (byte)249));
    }

    [SkippableFact]
    public void SampleFile_StairSectionKeepsShadedPadTerrainBelowTheSuspendedFloor()
    {
        string? path = TestFiles.TryFind("Test_2022.rvt") ?? TestFiles.TryFind("rac_basic_sample_project.rvt");
        if (path == null) throw new SkipException("The architectural sample RVT is not available.");
        var document = RvtDocument.Open(path);
        var view = Assert.Single(document.Elements, e =>
            e.CategoryId == (int)BuiltInCategory.OST_Views && e.Name == "Stair Section");
        var section = Assert.IsType<ElevationPrinter.ElevationContent>(
            ElevationPrinter.Collect(document, "section", planeView: view, viewportScale: 50));

        // The small terrain facet covers the gap between the suspended floor and the pad.
        const double x = -3600, y = -1400;
        var side = Assert.Single(section.Context, shape => shape.Terrain
            && ElevationPrinter.ClipToWindow(shape.Points, x - 1, x + 1, y - 1, y + 1).Count >= 3);
        Assert.NotNull(section.AmbientTones);
        var shade = Assert.Contains(side.Points, section.AmbientTones);
        // Shaded, not white. The building pad casts no ambient shadow here, only the terrain does.
        Assert.All(shade.Image.Rgb, tone => Assert.InRange(tone, (byte)170, (byte)230));
    }

    [SkippableFact]
    public void SampleFile_EastClipsTheSteelColumnBehindTheUpperWall()
    {
        string? path = TestFiles.TryFind("Test_2022.rvt") ?? TestFiles.TryFind("rac_basic_sample_project.rvt");
        if (path is null) throw new SkipException("The architectural sample RVT is not available.");
        var document = RvtDocument.Open(path);
        var view = Assert.Single(document.Elements, e =>
            e.CategoryId == (int)BuiltInCategory.OST_Views && e.Name == "East");
        var elevation = Assert.IsType<ElevationPrinter.ElevationContent>(
            ElevationPrinter.Collect(document, "east", planeView: view, viewportScale: 100));

        var uprights = elevation.Edges.Where(edge =>
            edge.CategoryId == (int)BuiltInCategory.OST_StructuralColumns
            && Math.Abs(edge.X1 - edge.X2) < 1e-6 && edge.X1 is > 2798 and < 2926).ToList();
        Assert.Contains(uprights, edge => Math.Min(edge.Y1, edge.Y2) < 5500
            && Math.Abs(Math.Max(edge.Y1, edge.Y2) - 5700) < 0.1);
        Assert.DoesNotContain(uprights, edge => Math.Max(edge.Y1, edge.Y2) > 5700.1);
    }

    [SkippableFact]
    public void SampleFile_StairDetailWindowFramesTheStair()
    {
        // The Main Stair Detail window (2.6 x 1.9 m around the stair) clips the model to the stair
        // enclosure instead of drawing the whole model.
        string? path = TestFiles.TryFind("Test_2022.rvt");
        if (path == null) throw new SkipException("Private fixture 'Test_2022.rvt' is not available.");
        var document = RvtDocument.Open(path);
        var view = document.Elements.FirstOrDefault(e =>
            e.CategoryId == (int)BuiltInCategory.OST_Views && e.Name == "Main Stair Detail");
        Assert.NotNull(view);

        var content = ElevationPrinter.Collect(document, "section", false, view, (2600, 1900));

        Assert.NotNull(content);
        Assert.True(content!.MaxX - content.MinX < 3000,
            $"detail width is {content.MaxX - content.MinX:0} mm");
        Assert.True(content.MaxY - content.MinY < 2500,
            $"detail height is {content.MaxY - content.MinY:0} mm");
        Assert.Contains(view.Id, document.RawData.OpaqueViewsWithSurfacePatterns!);
        var parent = Assert.Single(document.Elements, element =>
            element.Name == "Stair Section" && element.ViewCrop != null);
        Assert.Equal(parent.Id, view.SectionCallout?.ParentId);
        var a105 = Assert.Single(SheetComposer.Sheets(document), sheet => sheet.Number == "A105");
        var pdfPage = new PdfDocument().AddPage(PdfPageSize.A1.Landscape);
        DetailAnnotations.DrawCallouts(pdfPage, document,
            parent, parent.ViewCrop!, 50, 150, 350);
        Assert.Contains("q 1 J 1 j", pdfPage.Content);
        Assert.Contains("(4) Tj", pdfPage.Content);
        Assert.Contains("(A105) Tj", pdfPage.Content);
        var full = Assert.IsType<ElevationPrinter.ElevationContent>(
            ElevationPrinter.Collect(document, "section", planeView: view));
        var hatch = Assert.IsType<ElevationPrinter.SurfaceHatches>(full.Hatch);
        Assert.True(PenWidths.TryGetWidth(document, (int)BuiltInCategory.OST_WallsSurfacePattern,
            false, 20, out double width));
        Assert.Contains(hatch.Faces.Values, pattern =>
            pattern.Grid is { Segments.Length: 0, Target: 0, Orientation: 0 } grid
            && Math.Abs(grid.Offset * FeetToMillimetres - 3) < 1e-6
            && Math.Abs(grid.Angle - Math.PI / 2) < 1e-6 && pattern.Width == width);
        var (x0, y0, x1, y1) = SheetComposer.CropContentRect(view.ViewCrop!);
        Assert.Contains(Assert.IsAssignableFrom<IReadOnlyList<DetailAnnotations.LayerHatch>>(full.LayerHatches),
            layer => layer.Grids is [{ Segments.Length: 0, Target: 0 }]
                && ElevationPrinter.ClipToWindow(layer.Polygon, x0, x1, y0, y1).Count >= 3);
        var printDetail = Assert.IsType<ElevationPrinter.ElevationContent>(ElevationPrinter.Collect(document, "section",
            planeView: view, isDetail: true, cropWindow: SheetComposer.CropContentRect(view.ViewCrop!), viewportScale: 20));
        var slopingTubeEdges = printDetail.Edges.Where(edge => edge.CategoryId == (int)BuiltInCategory.OST_StairsRailing
            && Math.Abs(edge.X2 - edge.X1) > 50
            && Math.Abs((edge.Y2 - edge.Y1) / (edge.X2 - edge.X1) + 0.5468) < 0.01)
            .OrderBy(edge => Math.Abs(edge.X2 - edge.X1)).ToArray();
        // The two longer edges belong to the handrail. Each tube side has three spans between upright posts.
        Assert.Equal(50, slopingTubeEdges.Length);
        var first = slopingTubeEdges[0];
        double slope = (first.Y2 - first.Y1) / (first.X2 - first.X1);
        var sides = slopingTubeEdges[..^2].GroupBy(edge => Math.Round(edge.Y1 - slope * edge.X1, 1)).ToArray();
        Assert.Equal(16, sides.Length);
        Assert.All(sides, side =>
        {
            var spans = side.Select(edge => (Start: Math.Min(edge.X1, edge.X2), End: Math.Max(edge.X1, edge.X2)))
                .OrderBy(span => span.Start).ToArray();
            Assert.Equal(3, spans.Length);
            Assert.Equal(25, spans[1].Start - spans[0].End, 5);
            Assert.Equal(25, spans[2].Start - spans[1].End, 5);
        });
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    public void Collect_InksTheStairEdgeFromItsNearerFace(bool surfacePatterns, bool blocked, bool expected)
    {
        const int stairs = (int)BuiltInCategory.OST_Stairs;
        var view = SectionView(1, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        var stair = QuadWall(2, [[2, 0, 0], [2, 3, 0], [2, 3, 2], [2, 0, 2]], [1, 0, 0], stairs);
        stair.Geometry!.Faces.Add(QuadWall(3, [[2, 0, 0], [2, 3, 0], [2, 3, 2], [2, 0, 2]],
            [1, 0, 0], stairs).Geometry!.Faces[0]);
        stair.Geometry.Faces.Add(QuadWall(4, [[5, 0, 0], [5, 3, 0], [5, 3, 2], [5, 0, 2]],
            [1, 0, 0], stairs).Geometry!.Faces[0]);
        var wall = QuadWall(5, [[6, -1, -1], [6, 4, -1], [6, 4, 3], [6, -1, 3]], [1, 0, 0]);
        var document = blocked ? Document(view, stair, wall) : Document(view, stair);
        if (surfacePatterns) document.RawData.OpaqueViewsWithSurfacePatterns = new HashSet<int> { view.Id };

        var content = ElevationPrinter.Collect(document, "east", planeView: view)!;

        var outlines = content.Edges.Where(edge => edge.CategoryId == stairs).ToList();
        Assert.Equal(expected ? 4 : 0, outlines.Count);
        Assert.All(outlines, edge => Assert.Equal(-5 * FeetToMillimetres, edge.MidDepth, 6));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Collect_DistinguishesFineRailFacesWithTheSameProjection(bool crease, bool repeated)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        const int category = (int)BuiltInCategory.OST_StairsRailing;
        var rail = QuadWall(901, [[9, 0, 0], [9, 4, 0], [9, 4, 4]], [1, 0, 0], category);
        rail.Geometry!.Faces.Add(QuadWall(0, [[9, 0, 0], [9, 4, 4], [crease ? 8.5 : 9, 0, 4]],
            crease ? [8, -1, 1] : [1, 0, 0]).Geometry!.Faces[0]);
        rail.Geometry.Faces.Add(QuadWall(0, [[8, 4, 4], [8, 4, 0], [8, 0, 0]], [-1, 0, 0]).Geometry!.Faces[0]);
        rail.Geometry.Faces.Add(QuadWall(0, [[8, 0, 4], [8, 4, 4], [8, 0, 0]], [-1, 0, 0]).Geometry!.Faces[0]);
        foreach (var face in rail.Geometry.Faces) face.PlaneSurface = true;
        if (repeated) rail.Geometry.Faces.AddRange(rail.Geometry.Faces.ToArray());

        var content = ElevationPrinter.Collect(Document(view, rail), "section", planeView: view)!;

        Assert.Equal(crease ? 1 : 0, content.Edges.Count(edge => edge.X1 != edge.X2 && edge.Y1 != edge.Y2));
        if (!crease) Assert.Equal(4, content.Edges.Count);
    }

    [Theory]
    [InlineData(8.5, true, false, false)]
    [InlineData(8.5, true, true, false)]
    [InlineData(9.5, false, false, false)]
    [InlineData(9.5, true, false, true)]
    public void Collect_UsesTheNearTopRailEdgeForOcclusion(double coverDepth, bool visible, bool clipped, bool partlyCovered)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        const double height = 50 / FeetToMillimetres;
        var railing = QuadWall(600, [[8, 0, 0], [8, 6, 0], [8, 6, height], [8, 0, height]],
            [-1, 0, 0], (int)BuiltInCategory.OST_StairsRailing);
        var topRail = QuadWall(602, [[9, 0, 0], [9, 0, height], [9, 6, height], [9, 6, 0]],
            [1, 0, 0], (int)BuiltInCategory.OST_RailingTopRail);
        topRail.NativeRootClassName = "TopRail";
        var railFaces = topRail.Geometry!.Faces;
        railFaces.Add(railing.Geometry!.Faces[0]);
        railFaces.AddRange([
            Face([[8, 0, 0], [9, 0, 0], [9, 6, 0], [8, 6, 0]], [0, 0, -1]),
            Face([[8, 0, height], [8, 6, height], [9, 6, height], [9, 0, height]], [0, 0, 1]),
            Face([[8, 0, 0], [8, 0, height], [9, 0, height], [9, 0, 0]], [0, -1, 0]),
            Face([[8, 6, 0], [9, 6, 0], [9, 6, height], [8, 6, height]], [0, 1, 0]),
        ]);
        foreach (var face in railFaces) face.PlaneSurface = true;
        double coverStart = partlyCovered ? 1 : -1, coverEnd = partlyCovered ? 2 : 7;
        var cover = QuadWall(603, [[coverDepth, coverStart, -1], [coverDepth, coverEnd, -1],
            [coverDepth, coverEnd, 1], [coverDepth, coverStart, 1]], [1, 0, 0],
            (int)(partlyCovered ? BuiltInCategory.OST_CurtainWallMullions : BuiltInCategory.OST_Walls));

        double cropStart = 2 * FeetToMillimetres;
        var content = ElevationPrinter.Collect(Document(railing, topRail, cover), "section", planeView: view,
            cropWindow: clipped ? (cropStart, -100, 7 * FeetToMillimetres, 100) : null)!;

        var edges = content.Edges.Where(edge => edge.CategoryId == topRail.CategoryId && edge.Y1 == edge.Y2).ToArray();
        Assert.Equal(partlyCovered ? 4 : visible ? 2 : 0, edges.Length);
        Assert.All(edges, edge => Assert.Equal(-9 * FeetToMillimetres, edge.MidDepth, 6));
        if (partlyCovered)
        {
            double first = coverStart * FeetToMillimetres, last = coverEnd * FeetToMillimetres;
            Assert.Equal(2, edges.Count(edge => Math.Abs(Math.Min(edge.X1, edge.X2)) < 1e-6
                && Math.Abs(Math.Max(edge.X1, edge.X2) - first) < 1e-6));
            Assert.Equal(2, edges.Count(edge => Math.Abs(Math.Min(edge.X1, edge.X2) - last) < 1e-6
                && Math.Abs(Math.Max(edge.X1, edge.X2) - 6 * FeetToMillimetres) < 1e-6));
        }
        if (clipped)
        {
            Assert.All(edges, edge => Assert.Equal(cropStart, Math.Min(edge.X1, edge.X2), 6));
            Assert.DoesNotContain(content.Edges,
                edge => edge.CategoryId == topRail.CategoryId && edge.X1 == cropStart && edge.X2 == cropStart);
        }

        static GeoFace Face(double[][] points, double[] normal) => new() { OuterVertices = [.. points], Normal = normal };
    }

    [Fact]
    public void Collect_MarksCutEdgesOnThePlane()
    {
        // A sloped face straddling the section plane (x = 10 ft, looking -X): the clipped boundary on the
        // plane inks heavy, the natural edges thin.
        var view = SectionView(900, [10, 0, 5]);
        var document = Document(
            QuadWall(600, [[8, 0, 0], [12, 0, 3], [12, 4, 3], [8, 4, 0]], [-0.6, 0, 0.8]),
            view);

        var content = ElevationPrinter.Collect(document, "section", false, view, null)!;

        Assert.NotNull(content);
        var cut = Assert.Single(content!.Edges, e => e.IsCut);
        Assert.Equal(1.5 * FeetToMillimetres, cut.Y1, 0);
        Assert.Equal(1.5 * FeetToMillimetres, cut.Y2, 0);
        Assert.Contains(content.Edges, e => !e.IsCut);
    }

    [Theory]
    [InlineData("section", 100, false, 2)]
    [InlineData("section", 100, true, 2)]
    [InlineData("section", 50, false, 0)]
    [InlineData("east", 100, false, 1)]
    [InlineData("east", 100, true, 2)]
    public void Collect_DrawsOnlyTheUncoveredTerrainCut(string direction, int scale, bool withPad, int edgeCount)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, scale);
        var wall = QuadWall(600, [[9, -1, 0], [9, 1, 0], [9, 1, 3], [9, -1, 3]], [1, 0, 0]);
        var terrain = QuadWall(601, [[9, -4, 0], [11, -4, 0], [11, 4, 2], [9, 4, 2]],
            [0, -0.25, 1], (int)BuiltInCategory.OST_Topography);

        var pad = QuadWall(602, [[9, -2, -1], [11, -2, -1], [11, 2, -1], [9, 2, -1]],
            [0, 0, 1], (int)BuiltInCategory.OST_BuildingPad);
        var document = withPad ? Document(view, wall, terrain, pad) : Document(view, wall, terrain);
        var content = ElevationPrinter.Collect(document, direction, planeView: view)!;
        var grade = content.Edges.Where(e => e.CategoryId == terrain.CategoryId)
            .OrderBy(e => Math.Min(e.X1, e.X2)).ToArray();

        Assert.Equal(edgeCount, grade.Length);
        if (edgeCount == 0) return;
        Assert.All(grade, edge => Assert.True(edge.IsCut));
        Assert.Equal(-4 * FeetToMillimetres, Math.Min(grade[0].X1, grade[0].X2), 6);
        Assert.Equal(4 * FeetToMillimetres, Math.Max(grade[^1].X1, grade[^1].X2), 6);
        if (edgeCount == 2)
        {
            double cutEnd = (withPad ? 2 : 1) * FeetToMillimetres;
            Assert.Equal(-cutEnd, Math.Max(grade[0].X1, grade[0].X2), 6);
            Assert.Equal(cutEnd, Math.Min(grade[1].X1, grade[1].X2), 6);
        }
    }

    [Theory]
    [InlineData("section", 50, 0.925859375)]
    [InlineData("section", 100, 0.925859375)]
    [InlineData("east", 100, 1)]
    public void Collect_UsesTheLegacyTerrainPlaneForTheSectionGrade(
        string direction, int scale, double height)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, scale);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -5, -4, 5, 5, true);
        var terrain = QuadWall(901, [[9, 1, 0], [11, 1, 2], [11, 4, 2], [9, 4, 0]], [-1, 0, 1],
            (int)BuiltInCategory.OST_Topography);
        var wall = QuadWall(902, [[8, -5, 0], [8, -4, 0], [8, -4, 3], [8, -5, 3]], [1, 0, 0]);
        var document = Document(view, terrain, wall);
        document.RawData.SiteCutGraphics = (-3, 100);
        document.RawData.MaterialPatterns = new Dictionary<int, (int, int, int?)> { [100] = (101, 102, null) };
        var grid = new TfBlockDeserializer.PatternGrid(0, 0, 0, 0, 0.005, [0.004, 0.001]);
        document.RawData.FillPatterns =
            new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)> { [101] = ("Earth", [grid]) };

        var content = Assert.IsType<ElevationPrinter.ElevationContent>(
            ElevationPrinter.Collect(document, direction, planeView: view));
        var grade = Assert.Single(content.Edges, edge => edge.CategoryId == terrain.CategoryId && edge.IsCut);
        Assert.InRange(Math.Abs(grade.Y1 - height * FeetToMillimetres), 0, 1e-6);
        Assert.Equal(grade.Y1, grade.Y2, 6);
        Assert.Equal(grade, Assert.Single(content.GroundHatch!.Profile));
    }

    [Fact]
    public void JoinedGroundSpans_ConcealsProjectionBelowAPadStepAndKeepsExposedEdges()
    {
        var terrain = new ElevationPrinter.TerrainHatch(0, 0, 0,
            [
                new(2000, 700, 1000 + 1e-9, 700, 0, 0, -1, -1, 0, 0, 0, 0),
                new(0, 1000, 1000, 1000, 0, 0, -1, -1, 0, 0, 0, 0),
                new(3000, 1000, 4000, 1000, 0, 0, -1, -1, 0, 0, 0, 0),
            ], []);
        var seam = new ElevationPrinter.CollectedEdge(1000, 350, 1000, 1200, 0, 0, -1, -1, 0, 0, 0, 0);
        var gap = seam with { X1 = 2500, X2 = 2500 };
        var covers = ElevationPrinter.JoinedGroundSpans(terrain).ToList();

        Assert.Equal(2, covers.Count);
        var visible = ElevationPrinter.VisibleTerrainEdges([seam, gap], covers, [], coverBoundary: false).ToArray();
        Assert.Collection(visible,
            edge => Assert.Equal(seam with { Y1 = 700 }, edge),
            edge => Assert.Equal(gap, edge));
    }

    [Fact]
    public void WithoutSlabSeams_DropsTheSpanWhereASlabEdgeTouchesTheFloorAndKeepsTheRest()
    {
        const int floors = (int)BuiltInCategory.OST_Floors, edges = (int)BuiltInCategory.OST_EdgeSlab;
        // The floor's underside runs from 0 to 900; the slab edge's top lies on it from 300 to 900.
        var chords = new List<(double X1, double Y1, double X2, double Y2, double Nx, double Ny, double Nz, int TypeId,
            int CategoryId, double Depth)>
        {
            (900, -100, 0, -100, 0, 0, -1, 1, floors, 0),
            (900, -100, 300, -100, 0, 0, 1, 2, edges, 0),
            (900, -100, 300, -100, 0, 0, -1, 2, edges, 0),
            // Two floors that touch keep their own cut lines.
            (200, -100, 100, -100, 0, 0, 1, 3, floors, 0),
        };
        var owners = new Dictionary<int, (int ElementId, int CategoryId)>
        {
            [0] = (10, floors), [1] = (20, edges), [2] = (20, edges), [3] = (30, floors),
        };
        ElevationPrinter.CollectedEdge Chord(int i) => new(chords[i].X1, chords[i].Y1, chords[i].X2, chords[i].Y2, 0, 0, -1, -1, 0, 0, 0, 0,
            true, chords[i].CategoryId);

        var floor = Assert.Single(ElevationPrinter.WithoutSlabSeams(Chord(0), 0, owners, chords));
        Assert.Equal((300, -100, 0, -100), (floor.X1, floor.Y1, floor.X2, floor.Y2));
        Assert.Empty(ElevationPrinter.WithoutSlabSeams(Chord(1), 1, owners, chords));
        // A face turned the same way as the floor's underside is not a seam.
        Assert.Single(ElevationPrinter.WithoutSlabSeams(Chord(2), 2, owners, chords));
    }

    [Theory]
    [InlineData("section", 50, true, false, true)]
    [InlineData("section", 100, true, false, true)]
    [InlineData("section", 50, true, true, true)]
    [InlineData("section", 50, false, false, false)]
    [InlineData("east", 100, true, false, true)]
    [InlineData("east", 100, true, true, true)]
    [InlineData("east", 100, false, false, false)]
    [InlineData("east", 50, true, false, false)]
    public void Collect_CutsTheVerticalSideOfTerrainAtItsSavedPad(
        string direction, int scale, bool linked, bool wallCoversSide, bool drawsSide)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, scale);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -5, -4, 5, 5, true);
        var topography = QuadWall(901, [[9, 1, -1], [11, 3, -1], [11, 3, 2], [9, 1, 2]], [1, -1, 0],
            (int)BuiltInCategory.OST_Topography);
        var pad = QuadWall(902, [[9, -2, -1], [11, -2, -1], [11, 0, -1], [9, 0, -1]], [0, 0, 1],
            (int)BuiltInCategory.OST_BuildingPad);
        var surface = QuadWall(903, [[9, 3, 2], [11, 3, 2], [11, 4, 2], [9, 4, 2]], [0, 0, 1],
            (int)BuiltInCategory.OST_Topography);
        var wall = QuadWall(904, [[8, -5, 0], [8, -4, 0], [8, -4, 3], [8, -5, 3]], [1, 0, 0]);
        if (linked) topography.SerializedSiteBoundary = (surface.Id, pad.Id);
        const double sideX = 1.925859375;
        if (wallCoversSide)
        {
            wall.Geometry = ZoneBox(0, 2, sideX - 0.4, sideX);
            wall.BoundingBox = [8, sideX - 0.4, 0, 12, sideX, 2];
        }
        var document = Document(view, topography, pad, surface, wall);
        var content = Assert.IsType<ElevationPrinter.ElevationContent>(
            ElevationPrinter.Collect(document, direction, planeView: view));

        var sides = content.Edges.Where(edge => edge.CategoryId == topography.CategoryId && edge.IsCut
            && Math.Abs(edge.X1 - edge.X2) < 1e-6).ToArray();
        if (!drawsSide)
        {
            Assert.Empty(sides);
            return;
        }

        var side = Assert.Single(sides);
        Assert.InRange(Math.Abs(side.X1 - sideX * FeetToMillimetres), 0, 1e-6);
        Assert.Equal(-FeetToMillimetres, Math.Min(side.Y1, side.Y2), 6);
        Assert.Equal(wallCoversSide ? 0 : 2 * FeetToMillimetres, Math.Max(side.Y1, side.Y2), 6);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void Collect_UsesTheClosedWallSectionToMaskTheGrade(bool showPatterns, bool detail)
    {
        var view = SectionView(900, [10, 0, 0]);
        if (detail) Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        var terrain = QuadWall(601, [[9, -4, 1], [11, -4, 1], [11, 4, 1], [9, 4, 1]], [0, 0, 1],
            (int)BuiltInCategory.OST_Topography);
        var behind = QuadWall(602, [[7, -3, 0], [7, 3, 0], [7, 3, 3], [7, -3, 3]], [1, 0, 0]);
        behind.Geometry!.Faces[0].PlaneSurface = true;
        behind.Geometry.Faces[0].RenderStyleId = 200;
        var cutWall = QuadWall(603, [[9, -0.5, 0], [11, -0.5, 0], [11, -0.5, 2], [9, -0.5, 2]], [0, -1, 0]);
        cutWall.TypeId = 604;
        cutWall.BoundingBox = [9, -0.5, 0, 11, 0.5, 2];
        cutWall.Geometry!.Faces.AddRange([
            new() { OuterVertices = [[9, 0.5, 0], [11, 0.5, 0], [11, 0.5, 2], [9, 0.5, 2]], Normal = [0, 1, 0] },
            new() { OuterVertices = [[9, -0.5, 0], [11, -0.5, 0], [11, 0.5, 0], [9, 0.5, 0]], Normal = [0, 0, -1] },
            new() { OuterVertices = [[9, -0.5, 2], [11, -0.5, 2], [11, 0.5, 2], [9, 0.5, 2]], Normal = [0, 0, 1] },
        ]);
        var cutType = new Element
        {
            Id = cutWall.TypeId,
            SerializedHostTypeLayers = [new(BitConverter.DoubleToInt64Bits(1), 1, -1, 200, -1, 0, 1)],
        };
        var document = Document(view, terrain, behind, cutWall, cutType);
        var grid = new TfBlockDeserializer.PatternGrid(0, 0, 0, 0, 0.005, [0.004, 0.001]);
        document.RawData.SiteCutGraphics = (-3, 100);
        var materialGrid = new TfBlockDeserializer.PatternGrid(0, 0, 0, 0, 0.007, [0.002, 0.003], Target: 0, Orientation: 0);
        var cutGrid = materialGrid with { Angle = Math.PI / 4 };
        document.RawData.MaterialPatterns = new Dictionary<int, (int, int, int?)>
        {
            [100] = (101, -1, null), [200] = (103, 102, 0),
        };
        document.RawData.FillPatterns =
            new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
            {
                [101] = ("Earth", [grid]), [102] = ("Sand", [materialGrid]), [103] = ("Concrete", [cutGrid]),
            };
        document.RawData.OpaqueViewsWithSurfacePatterns = showPatterns ? new HashSet<int> { view.Id } : new HashSet<int>();
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        var crop = (-1500.0, -1000.0, 1500.0, 1500.0);
        var content = ElevationPrinter.Collect(document, "section", planeView: view,
            isDetail: detail, cropWindow: detail ? crop : null)!;
        // A Fine section window (a detail) prints the wall's dashed surface pattern like the overview does.
        if (showPatterns) Assert.Equal(materialGrid, Assert.Single(Assert.Single(content.Hatch!.DashedFaces).Value.Grids));
        else Assert.Null(content.Hatch);
        var mask = Assert.Single(content.GroundHatch!.SectionMasks!);
        Assert.Equal(4, mask.Count);
        Assert.Equal(2 * FeetToMillimetres * FeetToMillimetres, Math.Abs(PlanPrinter.SignedArea(mask)), 6);
        if (detail)
        {
            Assert.Same(mask, Assert.Single(content.DetailCutFaces!));
            var shaded = new PdfDocument().AddPage(PdfPageSize.A1.Landscape);
            ElevationPrinter.DrawContent(shaded, content, 20, 10, 10, 0.82, clipRect: crop);
            var projected = new PdfDocument().AddPage(PdfPageSize.A1.Landscape);
            ElevationPrinter.DrawContent(projected, content with { DetailCutFaces = null }, 20, 10, 10, 0.82,
                clipRect: crop);
            Assert.Contains("0.82 0.82 0.82 rg", shaded.Content);
            Assert.Equal(CountOccurrences(projected.Content, "\n1 g\n") + 1,
                CountOccurrences(shaded.Content, "\n1 g\n"));
        }
        else
        {
            Assert.Null(content.DetailCutFaces);
        }
        var grade = content.Edges.Where(edge => edge.CategoryId == terrain.CategoryId)
            .OrderBy(edge => Math.Min(edge.X1, edge.X2)).ToArray();
        Assert.Equal(2, grade.Length);
        Assert.Equal(-0.5 * FeetToMillimetres, Math.Max(grade[0].X1, grade[0].X2), 6);
        Assert.Equal(0.5 * FeetToMillimetres, Math.Min(grade[1].X1, grade[1].X2), 6);
        var projectedWall = Assert.Single(content.Edges, edge => edge.CategoryId == behind.CategoryId
            && edge.X1 == 3 * FeetToMillimetres && edge.X2 == edge.X1);
        Assert.Equal(FeetToMillimetres, Math.Min(projectedWall.Y1, projectedWall.Y2), 6);
        Assert.Contains(content.Edges, edge => edge.CategoryId == cutWall.CategoryId && edge.IsCut
            && Math.Min(edge.Y1, edge.Y2) == 0);

        if (detail) return;

        var elevation = ElevationPrinter.Collect(document, "east", planeView: view)!;
        var wallRing = Assert.Single(elevation.GroundHatch!.SectionMasks!);
        Assert.Equal(Math.Abs(PlanPrinter.SignedArea(mask)), Math.Abs(PlanPrinter.SignedArea(wallRing)), 6);
        Assert.Equal(4, elevation.Edges.Count(edge => edge.CategoryId == cutWall.CategoryId && edge.IsCut));
        if (showPatterns)
        {
            var hatch = Assert.Single(elevation.LayerHatches!);
            Assert.Same(wallRing, hatch.Polygon);
            Assert.Same(cutGrid, Assert.Single(hatch.Grids));
            Assert.Same(materialGrid, Assert.Single(Assert.Single(elevation.Hatch!.DashedFaces).Value.Grids));
        }
        else
        {
            Assert.Null(elevation.LayerHatches);
            Assert.Null(elevation.Hatch);
        }
        var pdf = new PdfDocument();
        ElevationPrinter.DrawContent(pdf.AddPage(PdfPageSize.A1.Landscape), elevation, 100, 10, 10);
        string drawing = PdfTestContent.Read(pdf);
        Assert.Contains("W* n", drawing);
        Assert.Contains("/Pattern cs", drawing);
        Assert.Equal(showPatterns ? 3 : 1, pdf.LinePatterns.Count);
    }

    [Theory]
    [InlineData(1.0, 0.0)]
    [InlineData(0.8, 0.6)]
    public void Collect_LaysTheWallSurfacePatternOutInThePlaneOfAFaceTurnedFromTheView(double normalX, double normalY)
    {
        // The view looks along -x from x = 10 with y to the right. The wall face stands at x = 7 and is turned about
        // the vertical, so a drafting pattern in its plane meets the view compressed by the cosine normalX.
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        double[] start = [7, 0, 0], end = [7 - 4 * normalY, 4 * normalX, 0];
        var wall = QuadWall(601, [start, end, [end[0], end[1], 3], [start[0], start[1], 3]], [normalX, normalY, 0]);
        wall.Geometry!.Faces[0].PlaneSurface = true;
        wall.Geometry.Faces[0].RenderStyleId = 200;
        var document = Document(view, wall);
        var grid = new TfBlockDeserializer.PatternGrid(0, 0, 0, 0, 0.007, [0.002, 0.003], Target: 0, Orientation: 0);
        document.RawData.MaterialPatterns = new Dictionary<int, (int, int, int?)> { [200] = (-1, 102, 0x787878) };
        document.RawData.FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
            { [102] = ("Sand", [grid]) };
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        document.RawData.OpaqueViewsWithSurfacePatterns = new HashSet<int> { view.Id };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        var hatches = Assert.IsType<ElevationPrinter.SurfaceHatches>(content.Hatch);
        var hatch = Assert.Single(hatches.DashedFaces).Value;
        Assert.Equal(normalX, hatch.Compression, 9);
        // The lattice starts where the perpendicular from the view origin meets the plane of the face.
        Assert.Equal(-(10 - 7) * normalX * normalY * FeetToMillimetres, hatch.AnchorShift, 6);
        Assert.Equal(new PdfColor(0x78 / 255d, 0x78 / 255d, 0x78 / 255d), hatch.Color);
        if (normalY == 0) return;

        var pdf = new PdfDocument();
        ElevationPrinter.DrawContent(pdf.AddPage(PdfPageSize.A1.Landscape), content, 100, 10, 10);
        string drawing = PdfTestContent.Read(pdf);
        double dashLength = 0.002 * FeetToMillimetres * normalX * 72 / 25.4;
        double period = 0.005 * FeetToMillimetres * normalX;
        double anchor = (hatches.AnchorX + hatch.AnchorShift - content.MinX) / 100 + 10;
        var starts = new List<double>();
        foreach (System.Text.RegularExpressions.Match segment in System.Text.RegularExpressions.Regex.Matches(drawing,
            @"(-?[\d.]+) (-?[\d.]+) m (-?[\d.]+) (-?[\d.]+) l"))
        {
            double[] c = [.. segment.Groups.Cast<System.Text.RegularExpressions.Group>().Skip(1)
                .Select(group => double.Parse(group.Value, System.Globalization.CultureInfo.InvariantCulture))];
            if (Math.Abs(c[1] - c[3]) < 1e-3 && Math.Abs(Math.Abs(c[2] - c[0]) - dashLength) < 0.01)
                starts.Add(Math.Min(c[0], c[2]) * 25.4 / 72);
        }
        Assert.True(starts.Count > 10, $"{starts.Count} whole dashes");
        Assert.All(starts, x =>
        {
            double cells = (x - anchor) / period;
            Assert.Equal(0, cells - Math.Round(cells), 2);
        });
    }

    [Theory]
    [InlineData(100, true)]
    [InlineData(101, false)]
    [InlineData(null, false)]
    public void Collect_TrimsOnlyWallCutSpansInsideAnotherWallOfTheSameMaterial(int? material, bool trimmed)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        var wall = QuadWall(601, [[9, 0, 0], [11, 0, 0], [11, 0, 2], [9, 0, 2]], [0, -1, 0]);
        wall.BoundingBox = [9, 0, 0, 11, 2, 2];
        wall.Geometry!.Faces.AddRange([
            new() { OuterVertices = [[9, 2, 0], [11, 2, 0], [11, 2, 2], [9, 2, 2]], Normal = [0, 1, 0] },
            new() { OuterVertices = [[9, 0, 0], [11, 0, 0], [11, 2, 0], [9, 2, 0]], Normal = [0, 0, -1] },
            new() { OuterVertices = [[9, 0, 2], [11, 0, 2], [11, 2, 2], [9, 2, 2]], Normal = [0, 0, 1] },
        ]);
        foreach (var face in wall.Geometry.Faces) face.RenderStyleId = 100;

        var crossing = QuadWall(602, [[9, -1, 1], [11, -1, 1], [11, 3, 1], [9, 3, 1]], [0, 0, -1]);
        crossing.Geometry!.Faces[0].RenderStyleId = material;
        var document = Document(view, wall, crossing);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        var content = ElevationPrinter.Collect(document, "section", planeView: view,
            isDetail: true, cropWindow: (-500, -500, 1000, 1000))!;

        var spans = content.Edges.Where(edge => edge.IsCut && edge.Y1 == FeetToMillimetres && edge.Y2 == edge.Y1)
            .Select(edge => (Start: Math.Round(Math.Min(edge.X1, edge.X2) / FeetToMillimetres, 9),
                End: Math.Round(Math.Max(edge.X1, edge.X2) / FeetToMillimetres, 9)))
            .OrderBy(span => span.Start).ToArray();
        if (trimmed)
            Assert.Equal([(-1d, 0d), (2d, 3d)], spans);
        else
            Assert.Equal([(-1d, 3d)], spans);
        Assert.Contains(content.Edges, edge => edge.IsCut && edge.Y1 == 0 && edge.Y2 == 0);
    }

    [Fact]
    public void Collect_ElevationGradeClipsPadsAndCrossingFacesAndIgnoresOffscreenWalls()
    {
        var view = SectionView(900, [10, 0, 0]);
        var terrain = QuadWall(601, [[9, -4, 0], [11, -4, 0], [11, 4, 2], [9, 4, 2]],
            [0, -0.25, 1], (int)BuiltInCategory.OST_Topography);
        var pad = QuadWall(602, [[9, -1, -1], [11, -1, -1], [11, 1, -1], [9, 1, -1]],
            [0, 0, 1], (int)BuiltInCategory.OST_BuildingPad);
        var rear = QuadWall(603, [[9, -3, 0], [9, 3, 0], [9, 3, 4], [9, -3, 4]], [1, 0, 0]);
        var crossing = QuadWall(604, [[9, 1.5, 0], [11, 3.5, 0], [11, 3.5, 4], [9, 1.5, 4]],
            [0.7071067811865476, -0.7071067811865476, 0]);
        var offscreen = QuadWall(605, [[11, -3.5, 0], [11, -2.5, 0], [11, -2.5, 4], [11, -3.5, 4]], [1, 0, 0]);

        var content = ElevationPrinter.Collect(Document(view, terrain, pad, rear, crossing, offscreen), "east",
            planeView: view)!;
        var grade = content.Edges.Where(e => e.CategoryId == terrain.CategoryId)
            .OrderBy(e => Math.Min(e.X1, e.X2)).ToArray();

        Assert.Equal(3, grade.Length);
        AssertSpan(grade[0], -4, -1);
        AssertSpan(grade[1], 1, 2.5);
        AssertSpan(grade[2], 3.5, 4);

        static void AssertSpan(ElevationPrinter.CollectedEdge edge, double from, double to)
        {
            Assert.Equal(from * FeetToMillimetres, Math.Min(edge.X1, edge.X2), 6);
            Assert.Equal(to * FeetToMillimetres, Math.Max(edge.X1, edge.X2), 6);
        }
    }

    [Theory]
    [InlineData(BuiltInCategory.OST_BuildingPad, false, true)]
    [InlineData(BuiltInCategory.OST_Floors, false, true)]
    [InlineData(BuiltInCategory.OST_Floors, true, true)]
    [InlineData(BuiltInCategory.OST_Floors, true, false)]
    [InlineData(BuiltInCategory.OST_Floors, false, true, 100)]
    [InlineData(BuiltInCategory.OST_Floors, false, false, 100)]
    [InlineData(BuiltInCategory.OST_Floors, false, true, 100, 2)]
    public void Collect_UsesAClosedSlabCutToMaskTheProjectionBehindIt(
        BuiltInCategory category, bool callout, bool closed, int scale = 50, int detail = 3)
    {
        var view = SectionView(900, [0, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, scale);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, detail);
        view.ViewCrop = new ViewCropFrame(0, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -4, -4, 4, 5, true);
        if (callout) view.SectionViewerId = 905;
        var pad = QuadWall(601, [[-1, -2, -2], [1, -2, -2], [1, 2, -2], [-1, 2, -2]], [0, 0, 1],
            (int)category);
        pad.BoundingBox = [-1, -2, -3, 1, 2, -2];
        pad.Geometry!.Faces.AddRange([
            Face([[-1, 2, -3], [1, 2, -3], [1, -2, -3], [-1, -2, -3]], [0, 0, -1]),
            Face([[-1, -2, -3], [1, -2, -3], [1, -2, -2], [-1, -2, -2]], [0, -1, 0]),
            Face([[-1, 2, -2], [1, 2, -2], [1, 2, -3], [-1, 2, -3]], [0, 1, 0]),
            Face([[-1, -2, -2], [-1, 2, -2], [-1, 2, -3], [-1, -2, -3]], [-1, 0, 0]),
            Face([[1, 2, -2], [1, -2, -2], [1, -2, -3], [1, 2, -3]], [1, 0, 0]),
        ]);
        pad.Geometry.BrepSolids = [new() { IsClosed = closed, FaceIndices = [0, 1, 2, 3, 4, 5] }];
        var wall = QuadWall(602, [[-2, -1, -4], [-2, 1, -4], [-2, 1, 1], [-2, -1, 1]], [1, 0, 0]);
        var document = Document(view, pad, wall);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        document.RawData.SectionViews = new Dictionary<int, (int, double, IReadOnlyList<double[]>?)>
        {
            [905] = (899, 0.02, null),
        };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        if (!closed || detail != 3)
        {
            Assert.Null(content.DetailCutFaces);
            return;
        }
        var mask = Assert.Single(content.DetailCutFaces!);
        Assert.Equal(4, mask.Count);
        Assert.Equal(-2 * FeetToMillimetres, mask.Max(point => point.Y), 6);
        Assert.Equal(-3 * FeetToMillimetres, mask.Min(point => point.Y), 6);
        Assert.DoesNotContain(content.Edges, edge => edge.CategoryId == (int)BuiltInCategory.OST_Walls
            && Math.Min(edge.Y1, edge.Y2) < -3 * FeetToMillimetres && Math.Max(edge.Y1, edge.Y2) > -2 * FeetToMillimetres);

        static GeoFace Face(double[][] vertices, double[] normal) =>
            new() { OuterVertices = [.. vertices], Normal = normal, PlaneSurface = true };
    }

    [Theory]
    [InlineData(true, true, true, 3, 2, true)]
    [InlineData(false, true, true, 3, 0, false)]
    [InlineData(true, false, true, 3, 0, false)]
    [InlineData(true, true, false, 3, 2, true)]
    [InlineData(true, true, false, 2, 2, false)]
    [InlineData(false, true, false, 3, 0, false)]
    [InlineData(true, false, false, 3, 0, false)]
    [InlineData(true, true, false, 3, 2, true, 100)]
    [InlineData(false, true, false, 3, 0, false, 100)]
    public void Collect_WallLayerBoundariesStopAtCutOpenings(
        bool closed, bool opaque, bool callout, int detailLevel, int capCount, bool drawLayers, int scale = 20)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, scale);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, detailLevel);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -3, -1, 3, 6, true);
        if (callout) view.SectionViewerId = 905;

        var geometry = ZoneBox(0, 5, -1, 1);
        geometry.Faces[2].InnerVertices = [[[9, -1, 2], [11, -1, 2], [11, -1, 3], [9, -1, 3]]];
        geometry.Faces[3].InnerVertices = [[[9, 1, 2], [9, 1, 3], [11, 1, 3], [11, 1, 2]]];
        geometry.Faces.AddRange([
            new() { Normal = [0, 0, 1], OuterVertices = [[9, -1, 2], [9, 1, 2], [11, 1, 2], [11, -1, 2]], PlaneSurface = true },
            new() { Normal = [0, 0, -1], OuterVertices = [[9, -1, 3], [11, -1, 3], [11, 1, 3], [9, 1, 3]], PlaneSurface = true },
            new() { Normal = [1, 0, 0], OuterVertices = [[9, -1, 2], [9, -1, 3], [9, 1, 3], [9, 1, 2]], PlaneSurface = true },
            new() { Normal = [-1, 0, 0], OuterVertices = [[11, -1, 2], [11, 1, 2], [11, 1, 3], [11, -1, 3]], PlaneSurface = true },
        ]);
        geometry.BrepSolids = [new() { IsClosed = closed, FaceIndices = [.. Enumerable.Range(0, geometry.Faces.Count)] }];
        var wall = new Element
        {
            Id = 901, CategoryId = (int)BuiltInCategory.OST_Walls, TypeId = 902,
            Geometry = geometry, BoundingBox = [8, -1, 0, 12, 1, 5],
            Location = new LocationCurve
            {
                CurveType = "Line", StartPoint = [8, 0, 0], EndPoint = [12, 0, 0], Direction = [1, 0, 0],
            },
            SerializedWallFlipped = false,
        };
        var wallType = new Element
        {
            Id = 902,
            SerializedHostTypeLayers =
            [
                new(BitConverter.DoubleToInt64Bits(0.5), 4, 0, -1, -1, 0, 0),
                new(BitConverter.DoubleToInt64Bits(1.5), 1, 0, -1, -1, 0, 0),
            ],
        };
        var document = Document(view, wall, wallType);
        if (opaque) document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        if (scale == 100) document.RawData.OpaqueViewsWithSurfacePatterns = new HashSet<int> { view.Id };
        document.RawData.SectionViews = new Dictionary<int, (int, double, IReadOnlyList<double[]>?)>
        {
            [905] = (899, 0.02, null),
        };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        var caps = content.DetailCutFaces ?? [];
        Assert.Equal(capCount, caps.Count);
        double interfaceX = 0.5 * FeetToMillimetres;
        var interfaces = content.Edges.Where(edge => edge.CategoryId == (int)BuiltInCategory.OST_Walls
            && Math.Abs(edge.X1 - interfaceX) < 1e-6 && Math.Abs(edge.X2 - interfaceX) < 1e-6)
            .Select(edge => (Math.Min(edge.Y1, edge.Y2) / FeetToMillimetres, Math.Max(edge.Y1, edge.Y2) / FeetToMillimetres))
            .OrderBy(span => span.Item1);
        Assert.Equal(drawLayers ? [(0d, 2d), (3d, 5d)] : [], interfaces);
        if (capCount != 0)
        {
            var heights = caps.OrderBy(cap => cap.Min(point => point.Y))
                .Select(cap => (cap.Min(point => point.Y) / FeetToMillimetres, cap.Max(point => point.Y) / FeetToMillimetres));
            Assert.Equal([(0d, 2d), (3d, 5d)], heights);
            var sideCuts = content.Edges.Where(edge => edge.IsCut && edge.CategoryId == wall.CategoryId
                && Math.Abs(edge.X1 - FeetToMillimetres) < 1e-6 && Math.Abs(edge.X2 - FeetToMillimetres) < 1e-6)
                .Select(edge => (Math.Min(edge.Y1, edge.Y2) / FeetToMillimetres, Math.Max(edge.Y1, edge.Y2) / FeetToMillimetres))
                .OrderBy(span => span.Item1);
            Assert.Equal([(0d, 2d), (3d, 5d)], sideCuts);
        }
    }

    [Theory]
    [InlineData(true, 8, true)]
    [InlineData(false, 8, true)]
    [InlineData(true, 7, true)]
    [InlineData(true, 8, false)]
    public void Collect_ClipsSharedProjectionSpanOfJoinedCalloutWalls(bool joined, double partnerDepth, bool callout)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, 3);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -3, -1, 3, 7, true);
        if (callout) view.SectionViewerId = 905;
        var wall = QuadWall(901, [[8, -2, 0], [8, 0, 0], [8, 0, 6], [8, -2, 6]], [1, 0, 0]);
        var partner = QuadWall(902, [[partnerDepth, 0, 2], [partnerDepth, 2, 2],
            [partnerDepth, 2, 4], [partnerDepth, 0, 4]], [1, 0, 0]);
        wall.Geometry!.Faces[0].PlaneSurface = true;
        partner.Geometry!.Faces[0].PlaneSurface = true;
        if (joined) partner.SerializedWallEndJoins = [new TfBlockDeserializer.WallEndJoin(0, wall.Id, 3, 0)];

        var document = Document(view, wall, partner);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        document.RawData.SectionViews = new Dictionary<int, (int, double, IReadOnlyList<double[]>?)>
        {
            [905] = (899, 0.02, null),
        };
        var content = Assert.IsType<ElevationPrinter.ElevationContent>(
            ElevationPrinter.Collect(document, "section", planeView: view));
        var spans = content.Edges.Where(edge => edge.CategoryId == wall.CategoryId && !edge.IsCut
            && edge.X1 == 0 && edge.X2 == 0).ToArray();
        if (joined && partnerDepth == 8 && callout)
        {
            var heights = spans.OrderBy(edge => Math.Min(edge.Y1, edge.Y2))
                .Select(edge => (Math.Min(edge.Y1, edge.Y2) / FeetToMillimetres,
                    Math.Max(edge.Y1, edge.Y2) / FeetToMillimetres));
            Assert.Equal([(0d, 2d), (4d, 6d)], heights);
        }
        else
        {
            Assert.Contains(spans, edge => Math.Min(edge.Y1, edge.Y2) == 0
                && Math.Max(edge.Y1, edge.Y2) == 6 * FeetToMillimetres);
        }
    }

    [Theory]
    [InlineData(BuiltInCategory.OST_Walls, 9, true, true)]
    [InlineData(BuiltInCategory.OST_StairsRailing, 9, true, true)]
    [InlineData(BuiltInCategory.OST_StairsRailing, 7, true, false)]
    [InlineData(BuiltInCategory.OST_Walls, 9, false, true)]
    [InlineData(BuiltInCategory.OST_StairsRailing, 9, false, true)]
    [InlineData(BuiltInCategory.OST_StairsRailing, 7, false, false)]
    public void Collect_ClipsUprightsAtANearerProjectedSlabInAnOpaqueSection(
        BuiltInCategory category, double slabDepth, bool callout, bool clipped)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -2, -1, 5, 5, true);
        if (callout) view.SectionViewerId = 905;
        var upright = QuadWall(901, [[8, 0, 0], [8, 1, 0], [8, 1, 3], [8, 0, 3]], [1, 0, 0], (int)category);
        var slab = QuadWall(902, [[slabDepth, -1, 1], [slabDepth, 2, 1], [slabDepth, 2, 2], [slabDepth, -1, 2]],
            [1, 0, 0], (int)BuiltInCategory.OST_Floors);
        slab.Geometry!.Faces[0].PlaneSurface = true;
        var document = Document(view, upright, slab);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        document.RawData.SectionViews = new Dictionary<int, (int, double, IReadOnlyList<double[]>?)>
        {
            [905] = (899, 0.02, null),
        };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        var spans = content.Edges.Where(edge => edge.CategoryId == (int)category && edge.X1 == 0 && edge.X2 == 0)
            .Select(edge => (Math.Round(Math.Min(edge.Y1, edge.Y2) / FeetToMillimetres, 9),
                Math.Round(Math.Max(edge.Y1, edge.Y2) / FeetToMillimetres, 9)))
            .OrderBy(span => span.Item1).ToArray();
        Assert.Equal(clipped ? [(0d, 1d), (2d, 3d)] : [(0d, 3d)], spans);
    }

    [Theory]
    [InlineData(BuiltInCategory.OST_SpecialityEquipment, false, false)]
    [InlineData(BuiltInCategory.OST_Casework, true, true)]
    [InlineData(BuiltInCategory.OST_IOSModelGroups, false, true)]
    [InlineData(BuiltInCategory.OST_SpecialityEquipment, null, true)]
    public void Collect_GivesNoCutLineToACategoryRevitNeverCuts(BuiltInCategory category, bool? cutStyle,
        bool expectCut)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        // Both side faces cross the view plane at y = 4 ft, the one of the item listed ahead of the wall's.
        Element Crossing(int id, int itemCategory, double top)
        {
            var side = QuadWall(id, [[7, 4, 0], [11, 4, 0], [11, 4, top], [7, 4, top]], [0, 1, 0], itemCategory);
            side.Geometry!.Faces[0].PlaneSurface = true;
            return side;
        }
        var item = Crossing(901, (int)category, 2);
        var wall = Crossing(902, (int)BuiltInCategory.OST_Walls, 2);
        var aside = QuadWall(903, [[2, 10, 0], [2, 12, 0], [2, 12, 2], [2, 10, 2]], [1, 0, 0]);
        var alone = Document(view, item, aside);
        var shared = Document(view, item, wall, aside);
        // Object Styles give a cut style only to a category Revit can cut; null leaves the category without styles.
        var styles = new Dictionary<int, (int, int, int, int, int, int)>
        {
            [1] = ((int)BuiltInCategory.OST_Walls, -1, 1, 1, 0, 0),
            [2] = ((int)BuiltInCategory.OST_Walls, -1, 2, 2, 0, 0),
        };
        if (cutStyle != null) styles[3] = ((int)category, -1, 1, 1, 0, 0);
        if (cutStyle == true) styles[4] = ((int)category, -1, 2, 2, 0, 0);
        foreach (var document in new[] { alone, shared })
        {
            document.RawData.GraphicsStylePens = styles;
            document.RawData.PenWidthTable = (new Dictionary<int, double[]> { [100] = [0.26 / 864, 1.0 / 864] }, []);
        }

        List<ElevationPrinter.CollectedEdge> Section(RvtDocument document) =>
            ElevationPrinter.Collect(document, "section", planeView: view)!.Edges
                .Where(edge => Math.Abs(edge.X1 - 4 * FeetToMillimetres) < 1e-6
                    && Math.Abs(edge.X2 - 4 * FeetToMillimetres) < 1e-6).ToList();

        var own = Section(alone);
        Assert.NotEmpty(own);
        Assert.All(own, edge => Assert.Equal(expectCut, edge.IsCut));
        // Where a wall's cut shares the line, the wall's pen prints it.
        if (cutStyle == false && category == BuiltInCategory.OST_SpecialityEquipment)
        {
            var line = Assert.Single(Section(shared));
            Assert.Equal((true, (int)BuiltInCategory.OST_Walls), (line.IsCut, line.CategoryId));
        }
    }

    [Theory]
    [InlineData(0.1, false, true, true)]
    [InlineData(0.1, true, false, false)]
    [InlineData(2.0, false, false, true)]
    // The far bound is the plane x = 5, behind the furniture, or x = 8, in front of it.
    [InlineData(0.1, false, true, true, 5.0)]
    [InlineData(0.1, false, false, false, 2.0)]
    public void Collect_StandsInTheSilhouetteForOverviewFurnitureThatInksNoLine(double size, bool covered,
        bool expectSilhouette, bool expectLines, double? farClip = null)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        // At the small size every face projects under the sliver area, so the face pipeline inks nothing.
        double s = size, top = 1.2 * size;
        var furniture = QuadWall(901, [[7, 0, 0], [7, s, 0], [7, s, s], [7, 0, s]], [1, 0, 0],
            (int)BuiltInCategory.OST_Furniture);
        furniture.NativeRootClassName = "FamilyInstance";
        furniture.NativeRootClassChain = ["FamilyInstance"];
        var geometry = furniture.Geometry!;
        geometry.Faces[0].PlaneSurface = true;
        geometry.Faces.AddRange([
            new() { OuterVertices = [[7, 0, s], [7, s, s], [7, 0, top]], Normal = [1, 0, 0], GeometryNode = 11, MeshMarker = 1 },
            new() { OuterVertices = [[6, 0, 0], [6, 0, top], [6, s, s], [6, s, 0]], Normal = [-1, 0, 0], PlaneSurface = true },
            new() { OuterVertices = [[6, 0, 0], [7, 0, 0], [7, 0, top], [6, 0, top]], Normal = [0, -1, 0], PlaneSurface = true },
            new() { OuterVertices = [[6, s, 0], [6, s, s], [7, s, s], [7, s, 0]], Normal = [0, 1, 0], PlaneSurface = true },
            new() { OuterVertices = [[6, 0, 0], [6, s, 0], [7, s, 0], [7, 0, 0]], Normal = [0, 0, -1], PlaneSurface = true },
            new() { OuterVertices = [[6, 0, top], [7, 0, top], [7, s, s], [6, s, s]], Normal = [0, 0.19611613513818404, 0.9805806756909202], PlaneSurface = true },
        ]);
        geometry.BrepSolids = [new() { IsClosed = true, FaceIndices = Enumerable.Range(0, geometry.Faces.Count).ToList() }];
        geometry.MeshNodes = [new GeometryNode(11, 0,
            [new BrFace { Marker = 1, SurfaceKind = SurfaceKind.Cylinder, Loops = [] }], 1)];
        // A wall aside gives the view something to print besides the furniture.
        double asideX = farClip.HasValue ? 9 : 2;
        var aside = QuadWall(903, [[asideX, 10, 0], [asideX, 12, 0], [asideX, 12, 2], [asideX, 10, 2]], [1, 0, 0]);
        if (farClip.HasValue)
            view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -10, -10, 20, 10, false)
            {
                FarClip = farClip,
            };
        var document = covered
            ? Document(view, furniture, aside,
                QuadWall(902, [[8, -1, -1], [8, 3, -1], [8, 3, 3], [8, -1, 3]], [1, 0, 0]))
            : Document(view, furniture, aside);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;
        var lines = content.Edges.Where(edge => edge.CategoryId == furniture.CategoryId).ToList();

        Assert.Equal(expectSilhouette, lines.Any(edge => edge.SilhouetteOwnerId == furniture.Id));
        Assert.Equal(expectLines, lines.Count > 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Collect_ShadesProjectedFurnitureFromBlockersWithAVisibleSurface(bool projectedBlocker)
    {
        var view = SectionView(900, [12, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 50);
        view.ViewCrop = new ViewCropFrame(12, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -2, -2, 5, 5, true);
        var furniture = QuadWall(901, [[8, 0, 0], [8, 1, 0], [8, 1, 1], [8, 0, 1]], [1, 0, 0],
            (int)BuiltInCategory.OST_Furniture);
        Assert.Single(furniture.Geometry!.Faces).PlaneSurface = true;
        var blocker = projectedBlocker
            ? QuadWall(902, [[9, -2, -2], [9, 2, -2], [9, 2, 2], [9, -2, 2]], [-1, 0, 0])
            : QuadWall(902, [[7, 1.1, -2], [11, 1.1, -2], [11, 1.1, 2], [7, 1.1, 2]], [0, -1, 0]);
        Assert.Single(blocker.Geometry!.Faces).PlaneSurface = true;
        var document = Document(view, furniture, blocker);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        document.RawData.ViewAmbientFractions = new Dictionary<int, double> { [view.Id] = 0.5 };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        var front = Assert.Single(content.Faces, face => Math.Abs(face.Depth + 8 * FeetToMillimetres) < 1e-6);
        Assert.Equal(253 / 255d, content.FaceFills![front.Points]);
        Assert.Equal(projectedBlocker, content.AmbientTones?.ContainsKey(front.Points) == true);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Collect_AddsFurnitureRoundoverToFineSectionOnlyWhereVisible(bool covered, bool callout)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, callout ? 20 : 50);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -2, -2, 15, 5, true);
        (double X, double Y)[] profile = [(6, 0), (8.2, 0), (8.2, 0.6),
            (8, 0.6 + Math.Sqrt(3) / 5), (7.8, 1), (6, 1)];
        var faces = profile.Zip(profile.Skip(1).Append(profile[0]), (a, b) =>
        {
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double length = Math.Sqrt(dx * dx + dy * dy);
            return new GeoFace
            {
                OuterVertices = [[a.X, a.Y, 0], [b.X, b.Y, 0], [b.X, b.Y, 2], [a.X, a.Y, 2]],
                Normal = [dy / length, -dx / length, 0],
                PlaneSurface = a.Y < 0.6 || a.X <= 7.8,
                GeometryNode = 11, MeshMarker = 1,
            };
        }).ToList();
        faces.Add(new() { Normal = [0, 0, -1], PlaneSurface = true,
            OuterVertices = Enumerable.Reverse(profile).Select(p => new double[] { p.X, p.Y, 0 }).ToList() });
        faces.Add(new() { Normal = [0, 0, 1], PlaneSurface = true,
            OuterVertices = profile.Select(p => new double[] { p.X, p.Y, 2 }).ToList() });
        var furniture = new Element
        {
            Id = 901, CategoryId = (int)BuiltInCategory.OST_Furniture,
            NativeRootClassName = "FamilyInstance", NativeRootClassChain = ["FamilyInstance"],
            Geometry = new()
            {
                Faces = faces,
                BrepSolids = [new() { IsClosed = true, FaceIndices = [.. Enumerable.Range(0, faces.Count)] }],
                MeshNodes = [new GeometryNode(11, 0,
                [
                    new BrFace
                    {
                        Marker = 1, SurfaceKind = SurfaceKind.Cylinder, Loops = [],
                        Cylinder = new() { Radius = 0.4, Origin = [7.8, 0.6, 0], Axis = [0, 0, 1],
                            Ref = [1, 0, 0], UScale = 1, HeightLo = 0, HeightHi = 2,
                            AngleLo = 0, AngleHi = Math.PI / 2 },
                    },
                ], 1)],
            },
        };
        var cover = QuadWall(902, [[9, 0.8, -1], [9, 1.2, -1], [9, 1.2, 3], [9, 0.8, 3]], [1, 0, 0]);
        cover.Geometry!.Faces[0].PlaneSurface = true;
        var document = covered ? Document(view, furniture, cover) : Document(view, furniture);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        if (callout)
        {
            view.SectionViewerId = 905;
            document.RawData.SectionViews = new Dictionary<int, (int, double, IReadOnlyList<double[]>?)>
            {
                [905] = (899, 0.02, null),
            };
        }

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;
        var edges = content.Edges.Where(edge => edge.CategoryId == furniture.CategoryId).ToList();
        Assert.Contains(edges, edge => !edge.SilhouetteOwnerId.HasValue
            && Math.Abs(edge.X1) < 1e-6 && Math.Abs(edge.X2) < 1e-6);
        Assert.Equal(!covered, edges.Any(edge => edge.SilhouetteOwnerId == furniture.Id
            && Math.Abs(edge.X1 - FeetToMillimetres) < 1e-6 && Math.Abs(edge.X2 - FeetToMillimetres) < 1e-6));
        double facetJoint = profile[3].Y * FeetToMillimetres;
        Assert.DoesNotContain(edges, edge => Math.Abs(edge.X1 - facetJoint) < 1e-6
            && Math.Abs(edge.X2 - facetJoint) < 1e-6);
    }

    [Theory]
    [InlineData(true, 5.0, true)]
    [InlineData(false, 5.0, false)]
    [InlineData(true, 3.0, false)]
    [InlineData(true, 5.0, true, true)]
    [InlineData(false, 5.0, false, true)]
    [InlineData(true, 5.0, false, true, true)]
    [InlineData(true, 5.0, true, false, false, true)]
    [InlineData(false, 5.0, false, false, false, true)]
    [InlineData(true, 3.0, false, false, false, true)]
    [InlineData(true, 5.0, false, false, false, true, true)]
    [InlineData(true, 5.0, true, false, false, true, false, true)]
    [InlineData(true, 5.0, false, false, false, true, true, true)]
    public void Collect_AddsTheClosedMeshSilhouetteAlongsideItsOriginalEdges(bool closed, double farClip, bool expected,
        bool furniture = false, bool singleBend = false, bool revolved = false, bool curvedProfile = false,
        bool cylindricalRim = false)
    {
        var view = FarClippedView(farClip);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        const double rimJointHeight = 2.898;
        (double X, double Z)[] profile = cylindricalRim
            ? [(7, 3), (7.25, 2.9), (7.3, rimJointHeight), (7.3, 2), (6.75, 2), (6.75, 2.9)]
            : [(7, 3), (7.25, 2.9), (7.25, 2), (6.75, 2), (6.75, 2.9)];
        var faces = profile.Zip(profile.Skip(1).Append(profile[0]), (a, b) =>
        {
            double dx = b.X - a.X, dz = b.Z - a.Z;
            double length = Math.Sqrt(dx * dx + dz * dz);
            return new GeoFace
            {
                Normal = [-dz / length, 0, dx / length],
                OuterVertices = [[a.X, 0, a.Z], [a.X, 4, a.Z], [b.X, 4, b.Z], [b.X, 0, b.Z]],
                GeometryNode = 11,
                MeshMarker = revolved ? 1u : 0u,
            };
        }).ToList();
        faces.Add(new() { Normal = [0, -1, 0], PlaneSurface = revolved, OuterVertices = profile.Select(p => new double[] { p.X, 0, p.Z }).ToList() });
        faces.Add(new() { Normal = [0, 1, 0], PlaneSurface = revolved, OuterVertices = profile.Select(p => new double[] { p.X, 4, p.Z }).ToList() });
        var fixture = new Element
        {
            Id = 901, CategoryId = (int)(furniture ? BuiltInCategory.OST_Furniture : BuiltInCategory.OST_LightingFixtures),
            Geometry = new() { Faces = faces, BrepSolids = [new() { IsClosed = closed, FaceIndices = [.. Enumerable.Range(0, faces.Count)] }] },
        };
        fixture.Geometry.MeshNodes = [new GeometryNode(11, 0, [new BrFace { Marker = 1, SurfaceKind = SurfaceKind.Cylinder, Loops = [] }], 1)];
        if (revolved)
        {
            fixture.Geometry.MeshNodes[0] = new GeometryNode(11, 0,
            [
                new BrFace
                {
                    Marker = 1, SurfaceKind = SurfaceKind.Revolved, Loops = [],
                    Revolved = new() { Origin = [7, 2, 0], Axis = [0, 0, 1], U0 = 0, V0 = 0,
                        ProfileStart = curvedProfile ? null : [7.25, 2, 2],
                        ProfileDir = curvedProfile ? null : [-0.25, 0, 1],
                        ArcCenter = curvedProfile ? [7, 2, 2] : null,
                        ArcE1 = curvedProfile ? [1, 0, 0] : null,
                        ArcE2 = curvedProfile ? [0, 0, 1] : null,
                        ArcRadius = curvedProfile ? 1 : 0,
                        GeEnvelope = [0, 1, 0, Math.PI] },
                },
            ], 1);
            if (cylindricalRim)
            {
                faces[1].MeshMarker = 2;
                faces[2].MeshMarker = 2;
                var node = fixture.Geometry.MeshNodes[0];
                fixture.Geometry.MeshNodes[0] = new GeometryNode(node.Node, 0, [.. node.Faces,
                    new BrFace
                    {
                        Marker = 2, SurfaceKind = SurfaceKind.Cylinder, Loops = [],
                        Cylinder = new() { Radius = 0.25, Origin = [7, 2, 2], Axis = [0, 0, 1], Ref = [1, 0, 0],
                            UScale = 1, HeightLo = 0, HeightHi = 0.9, AngleLo = 0, AngleHi = Math.PI },
                    },
                ], 2);
            }
            var mount = ZoneBox(0, 1, 5, 6).Faces;
            foreach (var face in mount)
                foreach (var point in face.OuterVertices!)
                    point[0] = 2 + point[0] / 2;
            fixture.Geometry.BrepSolids!.Add(new()
            {
                IsClosed = true, FaceIndices = [.. Enumerable.Range(faces.Count, mount.Count)],
            });
            faces.AddRange(mount);
        }
        if (furniture)
        {
            fixture.NativeRootClassName = "FamilyInstance";
            fixture.NativeRootClassChain = ["FamilyInstance"];
            int first = faces.Count;
            var otherFaces = faces.Select(face => new GeoFace
            {
                Normal = face.Normal, PlaneSurface = face.PlaneSurface, GeometryNode = 12,
                OuterVertices = face.OuterVertices!.Select(p => new[] { p[0], p[1] + 5, p[2] + 2 }).ToList(),
            }).ToList();
            faces.AddRange(otherFaces);
            fixture.Geometry.BrepSolids!.Add(new() { IsClosed = true, FaceIndices = [.. Enumerable.Range(first, otherFaces.Count)] });
            fixture.Geometry.MeshNodes.Add(new GeometryNode(12, 0,
            [
                new BrFace
                {
                    Marker = 2, SurfaceKind = SurfaceKind.Cylinder,
                    Cylinder = new() { Radius = 0.25, Origin = [7, 5, 5], Axis = [0, 1, 0], Ref = [1, 0, 0],
                        UScale = 1, HeightLo = 0, HeightHi = 4, AngleLo = 0, AngleHi = Math.PI },
                    Loops = [new() { Coedges = [Rim(10, 0), Rim(11, 4)] }],
                },
                new BrFace
                {
                    Marker = 3, SurfaceKind = SurfaceKind.Revolved,
                    Revolved = new() { Origin = [7, 5, 5], Axis = [0, 0, 1], V0 = 0, U0 = 0,
                        ArcCenter = [7, 5, 5], ArcRadius = 0.25, GeEnvelope = [0, Math.PI, 0, Math.PI / 2] },
                    Loops = [new() { Coedges = [Rim(10, 0)] }],
                },
                new BrFace
                {
                    Marker = 4, SurfaceKind = SurfaceKind.Revolved,
                    Revolved = new() { Origin = [7, 9, 5], Axis = [0, 0, 1], V0 = 0, U0 = 0,
                        ArcCenter = [7, 9, 5], ArcRadius = 0.25, GeEnvelope = [0, Math.PI, 0, Math.PI / 2] },
                    Loops = [new() { Coedges = [Rim(singleBend ? 12 : 11, 4)] }],
                },
            ], 3));
        }
        var diffuser = new Element { Id = 903, SerializedMaterialTransparency = 0.8 };
        faces[0].RenderStyleId = diffuser.Id;
        var wall = QuadWall(902, [[9, 0, 0], [9, 1, 0], [9, 1, 4], [9, 0, 4]], [1, 0, 0]);
        wall.Geometry!.Faces[0].PlaneSurface = true;
        var document = Document(view, fixture, wall, diffuser);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;
        var strokes = content.Edges.Where(edge => edge.CategoryId == fixture.CategoryId).ToList();
        Assert.Contains(strokes, edge => !edge.SilhouetteOwnerId.HasValue && edge.Y1 == 2 * FeetToMillimetres
            && edge.Y2 == edge.Y1);
        if (revolved)
            Assert.DoesNotContain(strokes, edge => edge.SilhouetteOwnerId == fixture.Id
                && Math.Max(edge.X1, edge.X2) > 4 * FeetToMillimetres + 1e-6);
        if (cylindricalRim && expected)
            Assert.DoesNotContain(strokes, edge => Math.Abs(edge.Y1 - rimJointHeight * FeetToMillimetres) < 1e-6
                && Math.Abs(edge.Y2 - edge.Y1) < 1e-6);
        var recovered = strokes.Where(edge => edge.SilhouetteOwnerId == fixture.Id
            && Math.Abs(edge.Y1 - 3 * FeetToMillimetres) < 1e-6 && Math.Abs(edge.Y2 - edge.Y1) < 1e-6).ToList();
        if (expected)
        {
            var edge = Assert.Single(recovered);
            Assert.Equal(FeetToMillimetres, Math.Min(edge.X1, edge.X2), 6);
            Assert.Equal(4 * FeetToMillimetres, Math.Max(edge.X1, edge.X2), 6);
        }
        else Assert.Empty(recovered);

        static MeshCoedge Rim(int marker, double height) => new()
        {
            EdgeMarker = marker, UvStart = [0, height], UvEnd = [Math.PI, height],
            Curve = new() { Kind = CurveKind.Arc, Lo = 0, Hi = Math.PI },
        };
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Collect_ProjectsSmallFurnitureSilhouetteFacetsWhenOpeningsAreEdgeOn(bool facingOpening)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -2, -1, 5, 5, true);
        view.SectionViewerId = 905;
        var furniture = QuadWall(901, [[7, 0, 0], [7, 0.1, 0], [7, 0.1, 0.5], [7, 0, 0.5]], [1, 0, 0],
            (int)BuiltInCategory.OST_Furniture);
        furniture.NativeRootClassName = "FamilyInstance";
        furniture.NativeRootClassChain = ["FamilyInstance"];
        var geometry = furniture.Geometry!;
        geometry.Faces[0].PlaneSurface = true;
        geometry.Faces.AddRange([
            new() { OuterVertices = [[7, 0, 0.5], [7, 0.1, 0.5], [7, 0, 0.6]], Normal = [1, 0, 0], GeometryNode = 11, MeshMarker = 1 },
            new() { OuterVertices = [[6, 0, 0], [6, 0, 0.6], [6, 0.1, 0.5], [6, 0.1, 0]], Normal = [-1, 0, 0], PlaneSurface = true },
            new() { OuterVertices = [[6, 0, 0], [7, 0, 0], [7, 0, 0.6], [6, 0, 0.6]], Normal = [0, -1, 0], PlaneSurface = true },
            new() { OuterVertices = [[6, 0.1, 0], [6, 0.1, 0.5], [7, 0.1, 0.5], [7, 0.1, 0]], Normal = [0, 1, 0], PlaneSurface = true },
            new() { OuterVertices = [[6, 0, 0], [6, 0.1, 0], [7, 0.1, 0], [7, 0, 0]], Normal = [0, 0, -1], PlaneSurface = true },
            new() { OuterVertices = [[6, 0, 0.6], [7, 0, 0.6], [7, 0.1, 0.5], [6, 0.1, 0.5]], Normal = [0, 0.7071067811865476, 0.7071067811865476], PlaneSurface = true },
        ]);
        geometry.Faces[facingOpening ? 2 : 3].InnerLoops = [[0.01, 0.1, 0.08, 0.3]];
        geometry.BrepSolids = [new() { IsClosed = true, FaceIndices = Enumerable.Range(0, geometry.Faces.Count).ToList() }];
        geometry.MeshNodes = [new GeometryNode(11, 0,
            [new BrFace
            {
                Marker = 1, SurfaceKind = SurfaceKind.Cylinder, Loops = [],
                Cylinder = new CylinderSurface
                {
                    Radius = 0.1, Origin = [6.9, 0, 0.5], Axis = [0, 0, 1], Ref = [1, 0, 0],
                    UScale = 0.1, AngleLo = 0, AngleHi = Math.PI / 2, HeightLo = 0, HeightHi = 0.1,
                },
            }], 1)];
        var document = Document(view, furniture);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        document.RawData.SectionViews = new Dictionary<int, (int, double, IReadOnlyList<double[]>?)>
        {
            [905] = (899, 0.02, null),
        };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;
        var contour = content.Edges.Where(edge => edge.SilhouetteOwnerId == furniture.Id).ToList();
        Assert.Equal(!facingOpening, content.Faces.Any(face => face.Points.Count == 3
            && Math.Abs(face.Points.Max(point => point.Y) - 0.6 * FeetToMillimetres) < 1e-6));
        if (facingOpening)
            Assert.Empty(contour);
        else
            Assert.Contains(content.Edges, edge => edge.CategoryId == furniture.CategoryId
                && Math.Abs(edge.X1 - edge.X2) > 1
                && Math.Abs(Math.Max(edge.Y1, edge.Y2) - 0.6 * FeetToMillimetres) < 1e-6);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Collect_ProjectsFurnitureOpeningRimsAndRevealsEdgesBeyondThem(bool opening, bool covered)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        var furniture = QuadWall(901, [[8, 0, 0], [8, 4, 0], [8, 4, 3], [8, 0, 3]], [1, 0, 0],
            (int)BuiltInCategory.OST_Furniture);
        furniture.NativeRootClassName = "FamilyInstance";
        furniture.NativeRootClassChain = ["FamilyInstance"];
        var face = furniture.Geometry!.Faces[0];
        face.PlaneSurface = true;
        if (opening)
            face.InnerVertices = [[[8, 1, 0.5], [8, 1, 1.5], [8, 3, 1.5], [8, 3, 0.5]]];
        var backing = QuadWall(902, [[7, 0, 1], [7, 4, 1], [7, 4, 2.5], [7, 0, 2.5]], [1, 0, 0]);
        var cover = QuadWall(903, [[9, 0, 0], [9, 4, 0], [9, 4, 3], [9, 0, 3]], [1, 0, 0]);
        var document = covered ? Document(view, furniture, backing, cover) : Document(view, furniture, backing);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        var rims = content.Edges.Where(edge => edge.CategoryId == furniture.CategoryId
            && new[] { edge.X1, edge.X2 }.All(x => x >= FeetToMillimetres - 1e-6 && x <= 3 * FeetToMillimetres + 1e-6)
            && new[] { edge.Y1, edge.Y2 }.All(y => y >= 0.5 * FeetToMillimetres - 1e-6 && y <= 1.5 * FeetToMillimetres + 1e-6));
        Assert.Equal(opening && !covered ? 4 : 0, rims.Count());
        Assert.Equal(opening, content.FaceOpenings is { Count: 1 });
        var visibleBacking = content.Edges.Where(edge => edge.CategoryId == backing.CategoryId
            && Math.Abs(edge.Y1 - FeetToMillimetres) < 1e-6 && Math.Abs(edge.Y2 - FeetToMillimetres) < 1e-6);
        if (opening && !covered)
        {
            var edge = Assert.Single(visibleBacking);
            Assert.Equal(FeetToMillimetres, Math.Min(edge.X1, edge.X2), 6);
            Assert.Equal(3 * FeetToMillimetres, Math.Max(edge.X1, edge.X2), 6);
        }
        else Assert.Empty(visibleBacking);
    }

    [Theory]
    [InlineData(6, true, 2)]
    [InlineData(9, true, 0)]
    [InlineData(6, false, 0)]
    public void Collect_OutlinesSmallUprightFurniturePartOnlyInFrontOfTheBody(double bodyDepth, bool upright, int visible)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        var geometry = ZoneBox(0, 2, -1, 1);
        foreach (var face in geometry.Faces)
            foreach (var point in face.OuterVertices!)
                point[0] = bodyDepth + (point[0] - 10) / 8;
        const double radius = 0.025;
        var bottom = Rim(0.5);
        var top = Rim(1.1);
        int firstPart = geometry.Faces.Count;
        geometry.Faces.Add(new GeoFace { OuterVertices = [.. bottom.AsEnumerable().Reverse()], Normal = Direction(0, 0, -1), PlaneSurface = true, GeometryNode = 32 });
        geometry.Faces.Add(new GeoFace { OuterVertices = top, Normal = Direction(0, 0, 1), PlaneSurface = true, GeometryNode = 32 });
        for (int i = 0; i < bottom.Count; i++)
        {
            int next = (i + 1) % bottom.Count;
            double angle = (i + 0.5) * Math.PI / 4;
            geometry.Faces.Add(new GeoFace
            {
                OuterVertices = [bottom[i], bottom[next], top[next], top[i]],
                Normal = Direction(Math.Cos(angle), Math.Sin(angle), 0), GeometryNode = 32, MeshMarker = 1,
            });
        }
        geometry.BrepSolids =
        [
            new() { IsClosed = true, FaceIndices = [.. Enumerable.Range(0, firstPart)] },
            new() { IsClosed = true, FaceIndices = [.. Enumerable.Range(firstPart, geometry.Faces.Count - firstPart)] },
        ];
        geometry.MeshNodes = [new GeometryNode(32, 0,
        [
            new BrFace { Marker = 1, SurfaceKind = SurfaceKind.Cylinder, Loops = [],
                Cylinder = new() { Origin = [8, 0, 0.5], Axis = [0, 0, 1], Ref = [1, 0, 0],
                    Radius = radius, HeightLo = 0, HeightHi = 0.6, AngleLo = 0, AngleHi = 2 * Math.PI, UScale = 1 } },
        ], 1, upright ? null : [1, 0, 0, 0, 0, -1, 0, 1, 0, 0, 0.8, 0.8])];
        var furniture = new Element
        {
            Id = 901, CategoryId = (int)BuiltInCategory.OST_Furniture, Geometry = geometry,
            NativeRootClassName = "FamilyInstance", NativeRootClassChain = ["FamilyInstance"],
        };
        var document = Document(view, furniture);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        Assert.Equal(visible, content.Edges.Count(edge => edge.SilhouetteOwnerId == furniture.Id
            && Math.Abs(Math.Sqrt(Math.Pow(edge.X2 - edge.X1, 2) + Math.Pow(edge.Y2 - edge.Y1, 2))
                - 0.6 * FeetToMillimetres) < 1e-6));

        List<double[]> Rim(double z) => Enumerable.Range(0, 8).Select(i =>
            Point(8 + radius * Math.Cos(i * Math.PI / 4), radius * Math.Sin(i * Math.PI / 4), z)).ToList();
        double[] Point(double x, double y, double z) => upright ? [x, y, z] : [x, 0.8 - z, 0.8 + y];
        double[] Direction(double x, double y, double z) => upright ? [x, y, z] : [x, -z, y];
    }

    [Theory]
    [InlineData(BuiltInCategory.OST_Walls, false)]
    [InlineData(BuiltInCategory.OST_StructuralFoundation, true)]
    public void Collect_ClipsAGroundTrimmedProjectionAgainstNearerOpaqueFaces(BuiltInCategory category, bool opening)
    {
        var view = SectionView(900, [10, 0, 0]);
        var terrain = QuadWall(601, [[9, -4, 0], [11, -4, 0], [11, 4, 0], [9, 4, 0]],
            [0, 0, 1], (int)BuiltInCategory.OST_Topography);
        var pad = QuadWall(602, [[9, -1, -1], [11, -1, -1], [11, 1, -1], [9, 1, -1]],
            [0, 0, 1], (int)BuiltInCategory.OST_BuildingPad);
        var rear = QuadWall(603, [[7, -3, -0.5], [7, 3, -0.5], [7, 3, 2], [7, -3, 2]],
            [1, 0, 0], (int)category);
        var front = QuadWall(604, [[9, 0.25, -0.75], [9, 1.25, -0.75], [9, 1.25, 0.25], [9, 0.25, 0.25]], [1, 0, 0]);
        var insidePad = QuadWall(605, [[8, 0.8, -0.4], [8, 0.9, -0.4], [8, 0.9, 1], [8, 0.8, 1]], [1, 0, 0]);
        var face = front.Geometry!.Faces[0];
        face.PlaneSurface = true;
        if (opening)
            face.InnerVertices = [[[9, 0.5, -0.65], [9, 0.75, -0.65], [9, 0.75, -0.35], [9, 0.5, -0.35]]];
        var document = Document(view, terrain, pad, rear, front, insidePad);
        document.RawData.OpaqueViewsWithSurfacePatterns = new HashSet<int> { view.Id };
        document.RawData.SiteCutGraphics = (-3, 100);
        document.RawData.MaterialPatterns = new Dictionary<int, (int, int, int?)> { [100] = (101, 102, null) };
        var grid = new TfBlockDeserializer.PatternGrid(0, 0, 0, 0, 0.005, [0.004, 0.001]);
        document.RawData.FillPatterns =
            new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)> { [101] = ("Earth", [grid]) };

        var content = ElevationPrinter.Collect(document, "east", planeView: view)!;

        var bottom = content.Edges.Where(edge => edge.CategoryId == (int)category
            && Math.Abs(edge.Y1 + 0.5 * FeetToMillimetres) < 1e-6 && Math.Abs(edge.Y2 - edge.Y1) < 1e-6)
            .Select(edge => (Left: Math.Round(Math.Min(edge.X1, edge.X2) / FeetToMillimetres, 9),
                Right: Math.Round(Math.Max(edge.X1, edge.X2) / FeetToMillimetres, 9))).OrderBy(span => span.Left).ToArray();
        Assert.Equal(opening ? [(-1d, 0.25d), (0.5d, 0.75d)] : [(-1d, 0.25d)], bottom);
        var upright = Assert.Single(content.Edges, edge => Math.Abs(edge.X1 - 0.9 * FeetToMillimetres) < 1e-6
            && Math.Abs(edge.X2 - edge.X1) < 1e-6);
        Assert.Equal(0.25 * FeetToMillimetres, Math.Min(upright.Y1, upright.Y2), 6);
        Assert.Equal(FeetToMillimetres, Math.Max(upright.Y1, upright.Y2), 6);
    }

    [Theory]
    [InlineData("east", 1.0, 100, false, false)]
    [InlineData("east", 1.0, 100, true, false)]
    [InlineData("section", 0.82, 100, true, false)]
    [InlineData("section", 0.82, 50, true, false)]
    [InlineData("section", 0.82, 20, true, true)]
    public void DrawContent_UsesTheSiteCutPatternBelowTheGradeAndPad(
        string direction, double faceFill, int viewScale, bool withPad, bool detail)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, viewScale);
        if (viewScale <= 50)
            view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -5, -4, 5, 5, true);
        var terrain = QuadWall(601, [[9, -4, 0], [11, -4, 0], [11, 4, 2], [9, 4, 2]],
            [0, -0.25, 1], (int)BuiltInCategory.OST_Topography);
        var pad = QuadWall(602, [[9, -1, -1], [11, -1, -1], [11, 1, -1], [9, 1, -1]],
            [0, 0, 1], (int)BuiltInCategory.OST_BuildingPad);
        var wall = QuadWall(603, [[9, -4, 0], [9, 4, 0], [9, 4, 4], [9, -4, 4]], [1, 0, 0]);
        var foundation = QuadWall(604, [[9, -0.5, -3], [9, 0.5, -3], [9, 0.5, -1], [9, -0.5, -1]], [1, 0, 0]);
        var document = withPad ? Document(view, terrain, pad, wall, foundation) : Document(view, terrain, wall, foundation);
        ElevationPrinter.ElevationContent Collect() => ElevationPrinter.Collect(document, direction,
            planeView: view, isDetail: detail, cropWindow: detail ? SheetComposer.CropContentRect(view.ViewCrop!) : null)!;
        var original = Collect();
        var grid = new TfBlockDeserializer.PatternGrid(0, 0, 0, 0, 0.005, [0.004, 0.001]);
        document.RawData.SiteCutGraphics = (-3, 100);
        document.RawData.MaterialPatterns = new Dictionary<int, (int, int, int?)> { [100] = (101, 102, null) };
        document.RawData.FillPatterns =
            new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)> { [101] = ("Earth", [grid]) };

        var hatched = Collect();
        Assert.NotNull(hatched.GroundHatch);
        Assert.Equal(-3 * FeetToMillimetres, hatched.GroundHatch.BaseY, 6);
        Assert.Equal(grid, Assert.Single(hatched.GroundHatch.Grids));

        var padCrop = (-300.0, -700.0, 300.0, 0.0);
        Assert.DoesNotContain("/Pattern cs", Render(original, padCrop));
        Assert.Contains("/Pattern cs", Render(hatched, padCrop));
        if (direction == "section")
        {
            Assert.Equal(original.Edges.ToArray(), hatched.Edges.ToArray());
            Assert.Equal(Strokes(original, padCrop), Strokes(hatched, padCrop));
            // These page limits lie inside the projected foundation. Covered hatches must emit no PDF strokes.
            var foundationCrop = (-105.0, -700.0, 105.0, -320.0);
            Assert.Equal(Strokes(original, foundationCrop), Strokes(hatched, foundationCrop));

            string shaded = Render(hatched, null);
            Assert.Contains("0.82 0.82 0.82 rg", shaded);
            Assert.True(shaded.IndexOf("/Pattern cs", StringComparison.Ordinal)
                < shaded.IndexOf("0.82 0.82 0.82 rg", StringComparison.Ordinal));
            Assert.Equal(shaded.Replace("0.82 0.82 0.82 rg", "1 1 1 rg", StringComparison.Ordinal),
                Render(hatched, null, unshadedHiddenLine: true));
            document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
            var opaque = Collect();
            Assert.Equal(Render(hatched, null, unshadedHiddenLine: !detail), Render(opaque, null));
        }
        else
        {
            Assert.Equal(original.Edges.Where(edge => edge.IsCut), hatched.Edges.Where(edge => edge.IsCut));
            var wallBottom = hatched.Edges.Where(edge => edge.CategoryId == wall.CategoryId
                && edge.Y1 == 0 && edge.Y2 == 0);
            if (withPad)
            {
                var exposed = Assert.Single(wallBottom);
                Assert.Equal(-FeetToMillimetres, exposed.X1, 6);
                Assert.Equal(FeetToMillimetres, exposed.X2, 6);
            }
            else Assert.Empty(wallBottom);
            Assert.True(Strokes(original, padCrop) > Strokes(hatched, padCrop));
            Assert.Equal(CountOccurrences(Render(original, padCrop), "1 g\n") + 1,
                CountOccurrences(Render(hatched, padCrop), "1 g\n"));
        }

        document.RawData.GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
        {
            [1000] = ((int)BuiltInCategory.OST_TopographySurface, -1, 2, 1, 0, -1),
        };
        document.RawData.PenWidthTable = (new Dictionary<int, double[]>
        {
            [20] = [0.18 / FeetToMillimetres],
            [50] = [0.18 / FeetToMillimetres],
            [100] = [0.1 / FeetToMillimetres],
        }, []);
        var styled = new PdfDocument();
        ElevationPrinter.DrawContent(styled.AddPage(PdfPageSize.A1.Landscape), hatched, viewScale, 10, 10,
            faceFill, document, clipRect: padCrop);
        Assert.Equal(viewScale < 100 ? 0.18 : 0.1, Assert.Single(styled.LinePatterns).Width, 6);

        int Strokes(ElevationPrinter.ElevationContent content, (double X0, double Y0, double X1, double Y1) crop)
            => CountOccurrences(Render(content, crop), " l S");

        string Render(ElevationPrinter.ElevationContent content, (double X0, double Y0, double X1, double Y1)? crop,
            bool unshadedHiddenLine = false)
        {
            var pdf = new PdfDocument();
            var page = pdf.AddPage(PdfPageSize.A1.Landscape);
            ElevationPrinter.DrawContent(page, content, viewScale, 10, 10, faceFill,
                clipRect: crop, unshadedHiddenLine: unshadedHiddenLine);
            return page.Content;
        }
    }

    [Theory]
    [InlineData("east", false)]
    [InlineData("east", true)]
    [InlineData("section", false)]
    [InlineData("section", true)]
    public void DrawContent_PrintsContinuousSoilGridsInTheSavedMaterialColor(string direction, bool mixed)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        var terrain = QuadWall(601, [[9, -4, 0], [11, -4, 0], [11, 4, 2], [9, 4, 2]], [0, -0.25, 1],
            (int)BuiltInCategory.OST_Topography);
        var wall = QuadWall(603, [[9, -4, 0], [9, 4, 0], [9, 4, 4], [9, -4, 4]], [1, 0, 0]);
        var document = Document(view, terrain, wall);
        document.RawData.SiteCutGraphics = (-3, 100);
        document.RawData.MaterialPatterns = new Dictionary<int, (int, int, int?)> { [100] = (101, 102, null) };
        document.RawData.MaterialCutPatternColors = new Dictionary<int, int> { [100] = 0x5a28a0 };
        var continuous = new TfBlockDeserializer.PatternGrid(Math.PI / 4, 0, 0, 0, 0.00625, []);
        var dashed = new TfBlockDeserializer.PatternGrid(0, 0, 0, 0, 0.005, [0.004, 0.001]);
        document.RawData.FillPatterns =
            new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
            {
                [101] = ("Earth", mixed ? [dashed, continuous] : [continuous]),
            };

        var content = Assert.IsType<ElevationPrinter.ElevationContent>(
            ElevationPrinter.Collect(document, direction, planeView: view));
        var pdf = new PdfDocument();
        ElevationPrinter.DrawContent(pdf.AddPage(PdfPageSize.A1.Landscape), content, 100, 10, 10,
            document: document, clipRect: (-500, -700, 500, 0));

        var color = new PdfColor(160 / 255d, 40 / 255d, 90 / 255d);
        Assert.Equal(mixed ? 2 : 1, pdf.LinePatterns.Count);
        Assert.All(pdf.LinePatterns, tile => Assert.Equal(color, tile.Color));
        var parallel = Assert.Single(pdf.LinePatterns, tile => tile.Segments == null);
        Assert.Equal(Math.PI / 4, parallel.Angle);
        Assert.Equal(0.00625 * FeetToMillimetres, parallel.Spacing, 8);
    }

    [Theory]
    [InlineData(0, -1)]
    [InlineData(0, 1)]
    [InlineData(0.1, 1)]
    public void Collect_UsesTheSoilSideOfAnInsetPadCutAlongAnAdjacentWall(double wallOffset, int soilSide)
    {
        const int terrain = (int)BuiltInCategory.OST_Topography;
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 50);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -5, -4, 5, 5, true);
        var pad = QuadWall(901, [[9, -4, -1], [11, -4, -1], [11, -3, -1], [9, -3, -1]], [0, 0, 1],
            (int)BuiltInCategory.OST_BuildingPad);
        var side = QuadWall(902, [[9, 3 * soilSide, -1], [11, soilSide, -1], [11, soilSide, 2], [9, 3 * soilSide, 2]],
            [1 / Math.Sqrt(2), soilSide / Math.Sqrt(2), 0], terrain);
        side.SerializedSiteBoundary = (903, pad.Id);
        double inside = (1.6 - wallOffset) * soilSide, outside = (2 - wallOffset) * soilSide;
        double left = Math.Min(inside, outside), right = Math.Max(inside, outside);
        var wall = new Element
        {
            Id = 904, CategoryId = (int)BuiltInCategory.OST_Walls,
            Geometry = ZoneBox(0, 1, left, right), BoundingBox = [8, left, 0, 12, right, 1],
        };
        var document = Document(view, pad, side, wall);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;
        var spans = content.Edges.Where(edge => edge.CategoryId == terrain && edge.IsCut)
            .Select(edge => (From: Math.Round(Math.Min(edge.Y1, edge.Y2) / FeetToMillimetres, 6),
                To: Math.Round(Math.Max(edge.Y1, edge.Y2) / FeetToMillimetres, 6), edge.TerrainSoilSide))
            .OrderBy(span => span.From);

        Assert.Equal(wallOffset == 0 ? [(-1d, 0d, 0), (0d, 1d, soilSide), (1d, 2d, 0)] : [(-1d, 2d, 0)], spans);
    }

    [Theory]
    [InlineData(BuiltInCategory.OST_EdgeSlab)]
    [InlineData(BuiltInCategory.OST_StructuralFraming)]
    public void Collect_FineSectionCoversTheSoilAndHatchesACutSlabEdgeOrBeam(BuiltInCategory category)
    {
        const int terrain = (int)BuiltInCategory.OST_Topography, material = 102, pattern = 103;
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, 3);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -5, -4, 5, 5, true);
        var body = new Element
        {
            Id = 901, CategoryId = (int)category,
            Geometry = ZoneBox(-1, 0, 1, 2), BoundingBox = [8, 1, -1, 12, 2, 0],
        };
        foreach (var face in body.Geometry!.Faces) face.NestedRenderStyleId = material;
        var soil = QuadWall(902, [[9, -4, -0.5], [11, -4, -0.5], [11, 4, -0.5], [9, 4, -0.5]], [0, 0, 1], terrain);
        // With a cut floor in the view, only the cut shapes cover the soil.
        var floor = new Element
        {
            Id = 903, CategoryId = (int)BuiltInCategory.OST_Floors,
            Geometry = ZoneBox(-1, 0, 3, 3.5), BoundingBox = [8, 3, -1, 12, 3.5, 0],
        };
        var document = Document(view, body, soil, floor);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        document.RawData.OpaqueViewsWithSurfacePatterns = new HashSet<int> { view.Id };
        document.RawData.FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
            { [pattern] = ("Test", [new(0, 0, 0, 0, 0.01, [0.01, 0.02], Target: 0)]) };
        document.RawData.MaterialPatterns = new Dictionary<int, (int, int, int?)> { [material] = (pattern, -1, null) };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;
        var spans = content.Edges.Where(edge => edge.CategoryId == terrain && edge.IsCut)
            .Select(edge => (From: Math.Round(Math.Min(edge.X1, edge.X2) / FeetToMillimetres, 6),
                To: Math.Round(Math.Max(edge.X1, edge.X2) / FeetToMillimetres, 6)))
            .OrderBy(span => span.From);

        Assert.Equal([(-4d, 1d), (2d, 3d), (3.5, 4d)], spans);
        Assert.Same(document.RawData.FillPatterns[pattern].Grids, Assert.Single(content.LayerHatches!).Grids);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Collect_PrintsAPadSideOverTheFaceOfASlabInADetailView(bool detail)
    {
        const int terrain = (int)BuiltInCategory.OST_Topography;
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 10);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -5, -4, 5, 5, true);
        var pad = QuadWall(901, [[9, -4, -1], [11, -4, -1], [11, -3, -1], [9, -3, -1]], [0, 0, 1],
            (int)BuiltInCategory.OST_BuildingPad);
        // The saved soil side lies a fraction of a micrometre inside the slab, as the two faces never match exactly.
        double face = 2 - 0.0004 / FeetToMillimetres;
        var side = QuadWall(902, [[9, face, -1], [11, face, -1], [11, face, 2], [9, face, 2]], [0, 1, 0], terrain);
        side.SerializedSiteBoundary = (903, pad.Id);
        var slab = new Element
        {
            Id = 904, CategoryId = (int)BuiltInCategory.OST_Floors,
            Geometry = ZoneBox(0, 1, 1.6, 2), BoundingBox = [8, 1.6, 0, 12, 2, 1],
        };
        var document = Document(view, pad, side, slab);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };

        var content = ElevationPrinter.Collect(document, "section", planeView: view, isDetail: detail,
            cropWindow: (-5 * FeetToMillimetres, -4 * FeetToMillimetres,
                5 * FeetToMillimetres, 5 * FeetToMillimetres))!;
        var spans = content.Edges.Where(edge => edge.CategoryId == terrain && edge.IsCut)
            .Select(edge => (From: Math.Round(Math.Min(edge.Y1, edge.Y2) / FeetToMillimetres, 6),
                To: Math.Round(Math.Max(edge.Y1, edge.Y2) / FeetToMillimetres, 6)))
            .OrderBy(span => span.From);

        Assert.Equal(detail ? [(-1d, 2d)] : [(-1d, 0d), (1d, 2d)], spans);
    }

    [Theory]
    [InlineData(1, false, 1)]
    [InlineData(2, true, 1)]
    [InlineData(1, false, 0.82)]
    [InlineData(2, true, 0.82)]
    public void DrawContent_ClipsTheTerrainPenToTheSoilSideOfACutPad(int terrainPen, bool extraInk, double faceFill)
    {
        const int pad = (int)BuiltInCategory.OST_BuildingPad;
        const int terrain = (int)BuiltInCategory.OST_Topography;
        var bottom = new ElevationPrinter.CollectedEdge(0, 300, 1000, 300, 0, 0, -1, -1,
            0, 0, 0, 0, IsCut: true, CategoryId: pad);
        var top = bottom with { Y1 = 500, Y2 = 500 };
        var grid = new TfBlockDeserializer.PatternGrid(0, 0, 0, 0, 0.005, [0.004, 0.001]);
        var hatch = new ElevationPrinter.TerrainHatch(0, 0, 0, [top], [grid],
            [[(0, 300), (1000, 300), (1000, 500), (0, 500)]]);
        var content = new ElevationPrinter.ElevationContent([], [], [], [], [bottom, top], 0, 0, 1000, 600, hatch);
        var document = Document();
        document.RawData.GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
        {
            [1] = (terrain, -1, 2, terrainPen, 0, 0),
            [2] = (pad, -1, 2, 3, 0, 0),
        };
        document.RawData.PenWidthTable = (new Dictionary<int, double[]>
        {
            [100] = [0.1 / FeetToMillimetres, 0.7 / FeetToMillimetres, 0.18 / FeetToMillimetres],
        }, []);
        var page = new PdfDocument().AddPage(PdfPageSize.A1.Landscape);

        ElevationPrinter.DrawContent(page, content, 100, 0, 0, faceFill, document);

        Assert.Contains("0.5102 w", page.Content);
        const string soilClipAndBand = "W n\n0 0 0 rg\n0 7.5118 m 28.3465 7.5118 l 28.3465 9.4961 l 0 9.4961 l h f";
        if (extraInk) Assert.Contains(soilClipAndBand, page.Content);
        else Assert.DoesNotContain(soilClipAndBand, page.Content);
    }

    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(-3, 0, false)]
    [InlineData(0, 0.25, false)]
    public void Collect_UsesAProjectionOnlyFixturePenWhereItsBaseMeetsACutPad(
        double depthOffset, double baseOffset, bool contact)
    {
        const int padCategory = (int)BuiltInCategory.OST_BuildingPad;
        const int fixtureCategory = (int)BuiltInCategory.OST_PlumbingFixtures;
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, 3);
        var pad = new Element
        {
            Id = 901, CategoryId = padCategory, Geometry = ZoneBox(-0.5, 0, -3, 3),
            BoundingBox = [8, -3, -0.5, 12, 3, 0],
        };
        var geometry = ZoneBox(baseOffset, baseOffset + 1, -1, 1);
        foreach (var face in geometry.Faces)
            foreach (var vertex in face.OuterVertices!)
                vertex[0] += depthOffset;
        geometry.BrepSolids = [new() { IsClosed = true, FaceIndices = [0, 1, 2, 3, 4, 5] }];
        var fixture = new Element
        {
            Id = 902, CategoryId = fixtureCategory, Geometry = geometry,
            BoundingBox = [8 + depthOffset, -1, baseOffset, 12 + depthOffset, 1, baseOffset + 1],
        };
        var document = Document(view, pad, fixture);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        document.RawData.GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
        {
            [1] = (padCategory, -1, 2, 2, 0, 0),
            [2] = (fixtureCategory, -1, 1, 1, 0, 0),
        };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;
        var topEdges = content.Edges.Where(edge => Math.Abs(edge.Y1) < 1e-6 && Math.Abs(edge.Y2) < 1e-6).ToArray();
        var padSpans = topEdges.Where(edge => edge.IsCut && edge.CategoryId == padCategory)
            .Select(edge => (Math.Round(Math.Min(edge.X1, edge.X2) / FeetToMillimetres, 6),
                Math.Round(Math.Max(edge.X1, edge.X2) / FeetToMillimetres, 6))).OrderBy(span => span.Item1);
        Assert.Equal(contact ? [(-3d, -1d), (1d, 3d)] : [(-3d, 3d)], padSpans);
        if (contact)
        {
            var projection = Assert.Single(topEdges, edge => !edge.IsCut && edge.CategoryId == fixtureCategory);
            Assert.Equal(2 * FeetToMillimetres, Math.Abs(projection.X2 - projection.X1), 6);
        }
    }

    [Theory]
    [InlineData(true, true, 1, true)]
    [InlineData(true, false, 1, false)]
    [InlineData(false, true, 1, false)]
    [InlineData(true, true, 0.82, false)]
    public void DrawContent_InksTheSoilSideOfACutWallAtAGradeStep(
        bool stepped, bool cut, double faceFill, bool drawsSoilCut)
    {
        const int walls = (int)BuiltInCategory.OST_Walls, terrain = (int)BuiltInCategory.OST_Topography;
        var highGrade = new ElevationPrinter.CollectedEdge(0, 500, 500, 500, 0, 0, -1, -1,
            0, 0, 0, 0, IsCut: true, CategoryId: terrain);
        double low = stepped ? 300 : 500;
        var lowGrade = highGrade with { X1 = 500, X2 = 1000, Y1 = low, Y2 = low };
        var wall = highGrade with { X1 = 500, X2 = 500, Y1 = 100, Y2 = 600, CategoryId = walls, IsCut = cut };
        var grid = new TfBlockDeserializer.PatternGrid(0, 0, 0, 0, 0.005, [0.004, 0.001]);
        var hatch = new ElevationPrinter.TerrainHatch(0, 0, 0, [highGrade, lowGrade], [grid],
            [[(500, 100), (600, 100), (600, 600), (500, 600)]]);
        var content = new ElevationPrinter.ElevationContent([], [], [], [], [wall], 0, 0, 1000, 600, hatch);
        var document = Document();
        document.RawData.GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
        {
            [1] = (terrain, -1, 2, 2, 0, 0),
            [2] = (walls, -1, 2, 1, 0, 0),
        };
        document.RawData.PenWidthTable = (new Dictionary<int, double[]>
        {
            [100] = [0.25 / FeetToMillimetres, 0.7 / FeetToMillimetres],
        }, []);
        var page = new PdfDocument().AddPage(PdfPageSize.A1.Landscape);

        ElevationPrinter.DrawContent(page, content, 100, 0, 0, faceFill, document);

        const string soilCut = "0 0 0 rg\n15.1654 8.5039 m 15.1654 14.1732 l 13.1811 14.1732 l 13.1811 8.5039 l h f";
        Assert.Equal(drawsSoilCut, page.Content.Contains(soilCut, StringComparison.Ordinal));
    }

    [Fact]
    public void Collect_CarvesCutChordsFromTransverseFaces()
    {
        // A face perpendicular to the view direction never outlines, so the cut flag never marks its boundary —
        // yet the section plane slices through it. The plane carves one chord out of the face: a vertical line
        // at the plane crossing spanning the full height. The sliver projection keeps the face itself out of the
        // drawing; the chord still inks.
        var view = SectionView(900, [10, 0, 5]);
        var document = Document(
            QuadWall(600, [[8, 2, 0], [12, 2, 0], [12, 2, 3], [8, 2, 3]], [0, 1, 0]),
            view);

        var content = ElevationPrinter.Collect(document, "section", false, view, null)!;

        Assert.NotNull(content);
        var chord = Assert.Single(content!.Edges, e => e.IsCut);
        Assert.Equal(chord.X1, chord.X2);
        Assert.Equal(2 * FeetToMillimetres, chord.X1, 3);
        Assert.Equal(0, chord.Y1, 0);
        Assert.Equal(3 * FeetToMillimetres, chord.Y2, 0);
    }

    [SkippableFact]
    public void Collect_KeepsCutEdgesWhenTheCropWindowClipsTheFace()
    {
        // A detail view clips its faces to the file crop before the edge pass. Clipping only the projected points
        // broke the one-to-one correspondence with the 3D ring, so `isCut` was never computed and the detail lost
        // its cut profile (the sample's Stair Section had 13 cut edges without a window and 0 with one). The ring
        // is clipped in 3D now and the projected points are rebuilt from it.
        string? path = TestFiles.TryFind("Test_2022.rvt") ?? TestFiles.TryFind("rac_basic_sample_project.rvt");
        if (path == null) throw new SkipException("Private fixture 'Test_2022.rvt' is not available.");
        var document = RvtDocument.Open(path);
        var view = document.Elements.FirstOrDefault(e => e.CategoryId == (int)BuiltInCategory.OST_Views
            && e.Name == "Stair Section");
        Assert.NotNull(view);
        if (view!.ViewCrop is not { Active: true } crop)
            throw new SkipException("The sample's Stair Section has no active crop.");

        var withoutWindow = ElevationPrinter.Collect(document, "section", false, view);
        var withWindow = ElevationPrinter.Collect(document, "section", false, view,
            cropWindow: SheetComposer.CropContentRect(crop));

        Assert.NotNull(withoutWindow);
        Assert.NotNull(withWindow);
        Assert.NotEmpty(withoutWindow!.Edges.Where(edge => edge.IsCut));
        Assert.NotEmpty(withWindow!.Edges.Where(edge => edge.IsCut));
        // The wall's cut face at x = 3982 mm is inside the crop in both runs.
        Assert.Contains(withWindow.Edges, edge => edge.IsCut && Math.Abs(edge.X1 - 3982) < 5 && Math.Abs(edge.X2 - 3982) < 5);
    }

    [SkippableFact]
    public void SampleFile_WallSectionDetailsHaveCutProfiles()
    {
        // The sample's wall-section details previously collected zero cut edges: their planes slice the walls,
        // but only transverse faces cross them, and transverse faces never outlined. The chords carve those
        // cross-sections now (wall strips, slab edges, window and door frames), which is what the reference
        // details draw.
        string? path = TestFiles.TryFind("Test_2022.rvt") ?? TestFiles.TryFind("rac_basic_sample_project.rvt");
        if (path == null) throw new SkipException("Private fixture 'Test_2022.rvt' is not available.");
        var document = RvtDocument.Open(path);
        var view = document.Elements.FirstOrDefault(e => e.CategoryId == (int)BuiltInCategory.OST_Views
            && e.Name == "Typ. Wall Section");
        Assert.NotNull(view);

        var content = ElevationPrinter.Collect(document, "section", false, view);

        Assert.NotNull(content);
        var cut = content!.Edges.Where(edge => edge.IsCut).ToList();
        Assert.True(cut.Count >= 10, $"Typ. Wall Section drew {cut.Count} cut edges");
        Assert.Contains(cut, edge => Math.Abs(edge.X2 - edge.X1) < 0.5);
        Assert.Contains(cut, edge => Math.Abs(edge.Y2 - edge.Y1) < 0.5);
    }

    [Theory]
    [InlineData(true, 10, true)]
    [InlineData(false, 10, false)]
    [InlineData(true, 11, false)]
    public void Collect_UsesTheCutMaterialInAnOrdinaryCroppedSection(bool active, double cropOriginX, bool visible)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        view.ViewCrop = new ViewCropFrame(cropOriginX, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -1, -1, 5, 2, active);
        var slab = QuadWall(600, [[8, 0, 0], [8, 4, 0], [12, 4, 0], [12, 0, 0]],
            [0, 0, -1], (int)BuiltInCategory.OST_Floors);
        slab.Geometry!.Faces.Add(new GeoFace
        {
            OuterVertices = [[8, 0, 1], [12, 0, 1], [12, 4, 1], [8, 4, 1]],
            Normal = [0, 0, 1],
        });
        slab.TypeId = 601;
        var type = new Element
        {
            Id = slab.TypeId,
            SerializedHostTypeLayers =
            [
                new(BitConverter.DoubleToInt64Bits(0.25), 1, -1, 700, -1, 0, 1),
                new(BitConverter.DoubleToInt64Bits(0.75), 1, -1, 701, -1, 1, 1),
            ],
        };
        var document = Document(view, slab, type);
        var grid = new TfBlockDeserializer.PatternGrid(Math.PI / 4, 0, 0, 0, 0.01, [], 0);
        document.RawData.MaterialPatterns = new Dictionary<int, (int, int, int?)> { [701] = (800, -1, null) };
        document.RawData.FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
        {
            [800] = ("Cut", [grid]),
        };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        if (!visible)
        {
            Assert.Null(content.LayerHatches);
            return;
        }
        var layer = Assert.Single(content.LayerHatches!);
        Assert.Same(grid, Assert.Single(layer.Grids));
        Assert.Equal(0, layer.Polygon.Min(p => p.Y), 6);
        Assert.Equal(0.75 * FeetToMillimetres, layer.Polygon.Max(p => p.Y), 6);
    }

    [Theory]
    [InlineData(BuiltInCategory.OST_Floors, 3, false, true)]
    [InlineData(BuiltInCategory.OST_Ceilings, 3, false, true)]
    [InlineData(BuiltInCategory.OST_Ceilings, 3, true, true)]
    [InlineData(BuiltInCategory.OST_Ceilings, 2, false, false)]
    public void Collect_DrawsTheSavedLayerInterfaceInAFineHorizontalCut(
        BuiltInCategory hostCategory, int detailLevel, bool callout, bool drawsInterface)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, detailLevel);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -3, -1, 3, 2, true);
        var geometry = ZoneBox(0, 1, -2, 2);
        geometry.BrepSolids = [new() { IsClosed = true, FaceIndices = [.. Enumerable.Range(0, geometry.Faces.Count)] }];
        var host = new Element
        {
            Id = 901, CategoryId = (int)hostCategory, TypeId = 902, BoundingBox = [8, -2, 0, 12, 2, 1],
            Geometry = geometry,
        };
        var type = new Element
        {
            Id = host.TypeId,
            SerializedHostTypeLayers =
            [
                new(BitConverter.DoubleToInt64Bits(0.25), 1, 0, -1, -1, 0, 0),
                new(BitConverter.DoubleToInt64Bits(0.75), 5, 0, -1, -1, 0, 0),
            ],
        };
        var document = Document(view, host, type);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        if (callout)
        {
            view.SectionViewerId = 905;
            document.RawData.SectionViews = new Dictionary<int, (int, double, IReadOnlyList<double[]>?)>
            {
                [905] = (899, 0.02, null),
            };
        }

        var content = Assert.IsType<ElevationPrinter.ElevationContent>(
            ElevationPrinter.Collect(document, "section", planeView: view));

        double interfaceY = 0.75 * FeetToMillimetres;
        var interfaces = content.Edges.Where(edge => edge.CategoryId == host.CategoryId
            && Math.Abs(edge.Y1 - interfaceY) < 1e-6 && Math.Abs(edge.Y2 - interfaceY) < 1e-6).ToArray();
        if (drawsInterface)
        {
            var edge = Assert.Single(interfaces);
            Assert.Equal(4 * FeetToMillimetres, Math.Abs(edge.X2 - edge.X1), 6);
        }
        else
            Assert.Empty(interfaces);
    }

    [Theory]
    [InlineData(3, true, true, true)]
    [InlineData(2, true, true, false)]
    [InlineData(3, false, true, false)]
    [InlineData(3, true, false, false)]
    public void Collect_UsesClosedWallMaterialHatchesInFineOverviewSections(
        int detail, bool patterns, bool closed, bool drawsHatch)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, detail);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0],
            -3, -1, 3, 5, true);
        var wall = QuadWall(901, [[9, 0, 0], [11, 0, 0], [11, 0, 3], [9, 0, 3]], [0, -1, 0]);
        wall.TypeId = 902;
        wall.SerializedWallFlipped = true;
        wall.Location = new LocationCurve { StartPoint = [9, 0.5, 0], EndPoint = [11, 0.5, 0], Direction = [1, 0, 0] };
        wall.BoundingBox = [9, 0, 0, 11, 1, 3];
        var faces = wall.Geometry!.Faces;
        faces.Add(new() { OuterVertices = [[9, 1, 0], [9, 1, 3], [11, 1, 3], [11, 1, 0]], Normal = [0, 1, 0] });
        faces.Add(new() { OuterVertices = [[9, 0, 0], [9, 1, 0], [11, 1, 0], [11, 0, 0]], Normal = [0, 0, -1] });
        faces.Add(new() { OuterVertices = [[9, 0, 0], [9, 0, 3], [9, 1, 3], [9, 1, 0]], Normal = [-1, 0, 0] });
        faces.Add(new() { OuterVertices = [[11, 0, 0], [11, 1, 0], [11, 1, 3], [11, 0, 3]], Normal = [1, 0, 0] });
        if (closed)
            faces.Add(new() { OuterVertices = [[9, 0, 3], [11, 0, 3], [11, 1, 3], [9, 1, 3]], Normal = [0, 0, 1] });

        var type = new Element
        {
            Id = wall.TypeId,
            SerializedHostTypeLayers =
            [
                new(BitConverter.DoubleToInt64Bits(0.25), 1, -1, 10, -1, 0, 1),
                new(BitConverter.DoubleToInt64Bits(0.75), 1, -1, 20, -1, 1, 1),
            ],
        };
        var document = Document(view, wall, type);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        if (patterns)
            document.RawData.OpaqueViewsWithSurfacePatterns = new HashSet<int> { view.Id };
        var grid = new TfBlockDeserializer.PatternGrid(Math.PI / 4, 0, 0, 0, 0.01, [], 0);
        document.RawData.MaterialPatterns = new Dictionary<int, (int, int, int?)> { [10] = (100, -1, null) };
        document.RawData.FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
            { [100] = ("Cut", [grid]) };

        var content = Assert.IsType<ElevationPrinter.ElevationContent>(
            ElevationPrinter.Collect(document, "section", planeView: view, viewportScale: 100));
        if (!drawsHatch)
        {
            Assert.Empty(content.LayerHatches ?? []);
            return;
        }
        var hatch = Assert.Single(content.LayerHatches!);
        Assert.Same(grid, Assert.Single(hatch.Grids));
        Assert.Equal(0, hatch.Polygon.Min(p => p.X), 6);
        Assert.Equal(0.25 * FeetToMillimetres, hatch.Polygon.Max(p => p.X), 6);
        Assert.Equal(0, hatch.Polygon.Min(p => p.Y), 6);
        Assert.Equal(3 * FeetToMillimetres, hatch.Polygon.Max(p => p.Y), 6);
        Assert.Equal(0.1, hatch.PenWidth);
    }

    [Theory]
    [InlineData(false, 1.6, 0.75)]
    [InlineData(true, 0.4, 1.25)]
    public void Collect_UsesTheWallMaterialBandsAndKeepsTheSpansBetweenCutEdges(
        bool flipped, double interruptedLayer, double continuousLayer)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        var wall = QuadWall(901, [[9, 0, 0], [11, 0, 0], [11, 0, 3], [9, 0, 3]], [0, -1, 0]);
        var side = QuadWall(902, [[9, 2, 0], [9, 2, 3], [11, 2, 3], [11, 2, 0]], [0, 1, 0]);
        wall.Geometry!.Faces.Add(side.Geometry!.Faces[0]);
        wall.SerializedWallFlipped = flipped;
        wall.Location = new LocationCurve { StartPoint = [9, 1, 0], EndPoint = [11, 1, 0], Direction = [1, 0, 0] };
        wall.TypeId = 903;
        var type = new Element
        {
            Id = 903,
            SerializedHostTypeLayers = [Layer(0.4), Layer(0.85), Layer(0.75)],
        };
        var cutFace = QuadWall(904, [[9, interruptedLayer, 1], [11, interruptedLayer, 1],
            [11, interruptedLayer, 2], [9, interruptedLayer, 2]], [0, 1, 0], (int)BuiltInCategory.OST_GenericModel);
        var document = Document(view, wall, type, cutFace);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };

        var content = Assert.IsType<ElevationPrinter.ElevationContent>(ElevationPrinter.Collect(document, "section", planeView: view,
            isDetail: true, cropWindow: (-100, -100, 1000, 1000), viewportScale: 20));
        var layers = content.Edges.Where(edge => !edge.IsCut && edge.CategoryId == wall.CategoryId).ToArray();
        Assert.Equal(3, layers.Length);
        Assert.Equal(new[] { (0d, 1d), (2d, 3d) }, Spans(interruptedLayer));
        Assert.Equal(new[] { (0d, 3d) }, Spans(continuousLayer));

        (double Start, double End)[] Spans(double position) => layers
            .Where(edge => Math.Abs(edge.X1 - position * FeetToMillimetres) < 1e-6)
            .Select(edge => (Math.Round(Math.Min(edge.Y1, edge.Y2) / FeetToMillimetres, 9),
                Math.Round(Math.Max(edge.Y1, edge.Y2) / FeetToMillimetres, 9)))
            .OrderBy(span => span.Item1).ToArray();

        static RvtIO.Internal.RawCompoundStructureLayer Layer(double feet) =>
            new(BitConverter.DoubleToInt64Bits(feet), 1, -1, 700, -1, 0, 1);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void Collect_OpaqueWallCutKeepsTheOpeningClear(bool opaque, bool isDetail)
    {
        var view = SectionView(910, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0],
            -4, -1, 4, 4, true);
        var wall = QuadWall(911, [[9, -1, 0], [11, -1, 0], [11, -1, 3], [9, -1, 3]], [0, -1, 0]);
        wall.BoundingBox = [9, -1, 0, 11, 1, 3];
        var faces = wall.Geometry!.Faces;
        faces[0].InnerVertices = [[[9.5, -1, 1], [10.5, -1, 1], [10.5, -1, 2], [9.5, -1, 2]]];
        faces.AddRange([
            new()
            {
                Normal = [0, 1, 0],
                OuterVertices = [[9, 1, 0], [9, 1, 3], [11, 1, 3], [11, 1, 0]],
                InnerVertices = [[[9.5, 1, 1], [9.5, 1, 2], [10.5, 1, 2], [10.5, 1, 1]]],
            },
            new() { Normal = [0, 0, -1], OuterVertices = [[9, -1, 0], [9, 1, 0], [11, 1, 0], [11, -1, 0]] },
            new() { Normal = [0, 0, 1], OuterVertices = [[9, -1, 3], [11, -1, 3], [11, 1, 3], [9, 1, 3]] },
            new() { Normal = [0, 0, 1], OuterVertices = [[9.5, -1, 1], [10.5, -1, 1], [10.5, 1, 1], [9.5, 1, 1]] },
            new() { Normal = [0, 0, -1], OuterVertices = [[9.5, -1, 2], [9.5, 1, 2], [10.5, 1, 2], [10.5, -1, 2]] },
        ]);
        var behind = QuadWall(912, [[7, -2, 0.5], [7, 2, 0.5], [7, 2, 1.5], [7, -2, 1.5]],
            [1, 0, 0], (int)BuiltInCategory.OST_GenericModel);
        wall.TypeId = 913;
        wall.SerializedWallFlipped = false;
        wall.Location = new LocationCurve { StartPoint = [9, 0, 0], EndPoint = [11, 0, 0], Direction = [1, 0, 0] };
        var type = new Element
        {
            Id = 913,
            SerializedHostTypeLayers =
            [
                new(BitConverter.DoubleToInt64Bits(0.75), 1, -1, 100, -1, 0, 1),
                new(BitConverter.DoubleToInt64Bits(1.25), 1, -1, 101, -1, 1, 1),
            ],
        };
        var document = Document(view, wall, type, behind);
        if (opaque) document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        var grid = new TfBlockDeserializer.PatternGrid(0, 0, 0, 0, 0.01, [], 0);
        document.RawData.MaterialPatterns = new Dictionary<int, (int, int, int?)> { [100] = (102, -1, null) };
        document.RawData.FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
            { [102] = ("Wall finish", [grid]) };

        var content = Assert.IsType<ElevationPrinter.ElevationContent>(ElevationPrinter.Collect(document, "section",
            planeView: view, isDetail: isDetail, cropWindow: isDetail ? (-1000, -100, 1000, 1000) : null, viewportScale: 20));

        bool maskProjection = opaque && isDetail;
        Assert.Equal(maskProjection ? 2 : 0, content.DetailCutFaces?.Count ?? 0);
        Assert.Equal(new[] { (-2d, 2d) }, Spans(1.5));
        Assert.Equal(maskProjection ? new[] { (-2d, -1d), (1d, 2d) } : new[] { (-2d, 2d) }, Spans(0.5));
        if (opaque)
        {
            var fills = content.LayerHatches!.OrderBy(fill => fill.Polygon.Min(point => point.Y)).ToArray();
            Assert.Equal(2, fills.Length);
            Assert.Equal(FeetToMillimetres, fills[0].Polygon.Max(point => point.Y), 6);
            Assert.Equal(2 * FeetToMillimetres, fills[1].Polygon.Min(point => point.Y), 6);
        }

        (double Start, double End)[] Spans(double elevation) => content.Edges
            .Where(edge => edge.CategoryId == behind.CategoryId && !edge.IsCut
                && Math.Abs(edge.Y1 - elevation * FeetToMillimetres) < 1e-6 && edge.Y1 == edge.Y2)
            .Select(edge => (Math.Round(Math.Min(edge.X1, edge.X2) / FeetToMillimetres, 9),
                Math.Round(Math.Max(edge.X1, edge.X2) / FeetToMillimetres, 9)))
            .OrderBy(span => span.Item1).ToArray();
    }

    [Theory]
    [InlineData(true, true, 3, 1, true)]
    [InlineData(false, true, 3, 1, false)]
    [InlineData(true, false, 3, 1, false)]
    [InlineData(true, true, 2, 1, false)]
    [InlineData(true, true, 3, 0.9, false)]
    public void Collect_ClipsFloorLayersToTheClosedFineSectionProfile(
        bool closed, bool opaque, int detailLevel, double thickness, bool drawsBoundary)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 50);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, detailLevel);
        view.ViewCrop = new(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -1, -1, 5, 2, true);
        var geometry = ZoneBox(0, 1, 0, 4);
        foreach (var face in geometry.Faces)
            face.OuterVertices = face.OuterVertices!.Select(p => new[] { p[0], p[1] * (1 - p[2] / 2) + p[2], p[2] }).ToList();
        geometry.Faces[2].Normal = [0, -Math.Sqrt(0.5), Math.Sqrt(0.5)];
        geometry.Faces[3].Normal = [0, Math.Sqrt(0.5), Math.Sqrt(0.5)];
        geometry.BrepSolids = [new() { IsClosed = closed, FaceIndices = [0, 1, 2, 3, 4, 5] }];
        var floor = new Element
        {
            Id = 901, TypeId = 902, CategoryId = (int)BuiltInCategory.OST_Floors,
            Geometry = geometry, BoundingBox = [8, 0, 0, 12, 4, 1],
        };
        var type = new Element
        {
            Id = 902,
            SerializedHostTypeLayers =
            [
                new(BitConverter.DoubleToInt64Bits(0.25), 4, 0, 903, -1, 0, 0),
                new(BitConverter.DoubleToInt64Bits(thickness - 0.25), 1, 0, -1, -1, 0, 0),
            ],
        };
        var document = Document(view, floor, type);
        if (opaque) document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        var grid = new TfBlockDeserializer.PatternGrid(0, 0, 0, 0, 0.01, [], 0);
        document.RawData.MaterialPatterns = new Dictionary<int, (int, int, int?)> { [903] = (904, -1, null) };
        document.RawData.FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
            { [904] = ("Finish", [grid]) };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;
        double interfaceY = 0.75 * FeetToMillimetres;
        var edges = content.Edges.Where(edge => edge.CategoryId == (int)BuiltInCategory.OST_Floors
            && Math.Abs(edge.Y1 - interfaceY) < 1e-6 && Math.Abs(edge.Y2 - interfaceY) < 1e-6);
        if (!drawsBoundary)
        {
            Assert.Empty(edges);
            return;
        }

        var boundary = Assert.Single(edges);
        Assert.Equal(0.75 * FeetToMillimetres, Math.Min(boundary.X1, boundary.X2), 6);
        Assert.Equal(3.25 * FeetToMillimetres, Math.Max(boundary.X1, boundary.X2), 6);
        var hatch = Assert.Single(content.LayerHatches!);
        Assert.Same(grid, Assert.Single(hatch.Grids));
        Assert.Equal(interfaceY, hatch.Polygon.Min(p => p.Y), 6);
        Assert.Equal(FeetToMillimetres, hatch.Polygon.Max(p => p.Y), 6);
        Assert.Equal(0.75 * FeetToMillimetres, hatch.Polygon.Min(p => p.X), 6);
        Assert.Equal(3.25 * FeetToMillimetres, hatch.Polygon.Max(p => p.X), 6);
    }

    [Theory]
    [InlineData(true, 1, 2)]
    [InlineData(true, 0.9, 0)]
    [InlineData(false, 1, 0)]
    public void Collect_DrawsRoofLayersOnlyWhenTheCutMatchesTheStoredThickness(
        bool opaque, double stackThickness, int count)
    {
        var view = SectionView(920, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        double drop = Math.Sqrt(1.25);
        int category = (int)BuiltInCategory.OST_Roofs;
        var roof = QuadWall(921, [[9, -2, 2], [11, -2, 2], [11, 2, 4], [9, 2, 4]],
            [0, -0.5, 1], category);
        roof.BoundingBox = [9, -2, 2 - drop, 11, 2, 4];
        roof.TypeId = 922;
        roof.Geometry!.Faces.AddRange([
            new()
            {
                Normal = [0, 0.5, -1],
                OuterVertices = [[9, -2, 2 - drop], [9, 2, 4 - drop], [11, 2, 4 - drop], [11, -2, 2 - drop]],
            },
            new()
            {
                Normal = [0, -1, 0],
                OuterVertices = [[9, -2, 2 - drop], [11, -2, 2 - drop], [11, -2, 2], [9, -2, 2]],
            },
            new()
            {
                Normal = [0, 1, 0],
                OuterVertices = [[9, 2, 4 - drop], [9, 2, 4], [11, 2, 4], [11, 2, 4 - drop]],
            },
        ]);
        var type = new Element
        {
            Id = roof.TypeId,
            SerializedHostTypeLayers = [Layer(0.25), Layer(0.5), Layer(stackThickness - 0.75)],
        };
        var doc = Document(view, roof, type);
        if (opaque) doc.RawData.OpaquePlanViews = new HashSet<int> { view.Id };

        var content = Assert.IsType<ElevationPrinter.ElevationContent>(ElevationPrinter.Collect(doc, "section",
            planeView: view, isDetail: true, cropWindow: (-500, 0, 500, 1400), viewportScale: 20));

        Assert.Equal(opaque ? 1 : 0, content.DetailCutFaces?.Count ?? 0);
        var lines = content.Edges.Where(edge => edge.CategoryId == category && !edge.IsCut && edge.FaceA < 0)
            .OrderByDescending(edge => edge.Y1 - 0.5 * edge.X1).ToArray();
        Assert.Equal(count, lines.Length);
        for (int i = 0; i < lines.Length; i++)
        {
            var edge = lines[i];
            double intercept = (3 - (0.25 + i * 0.5) * drop) * FeetToMillimetres;
            Assert.Equal(intercept, edge.Y1 - 0.5 * edge.X1, 6);
            Assert.Equal(intercept, edge.Y2 - 0.5 * edge.X2, 6);
            Assert.Equal(-500, Math.Min(edge.X1, edge.X2), 6);
            Assert.Equal(500, Math.Max(edge.X1, edge.X2), 6);
        }

        static RvtIO.Internal.RawCompoundStructureLayer Layer(double feet) =>
            new(BitConverter.DoubleToInt64Bits(feet), 1, -1, 10, -1, 0, 1);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void Collect_HatchesTheLayersOfAnObliqueRoofCutInADetailWithTheDetailPen(int discipline)
    {
        var view = SectionView(920, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, discipline);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        double drop = Math.Sqrt(1.25);
        var roof = QuadWall(921, [[9, -2, 2], [11, -2, 2], [11, 2, 4], [9, 2, 4]],
            [0, -0.5, 1], (int)BuiltInCategory.OST_Roofs);
        roof.BoundingBox = [9, -2, 2 - drop, 11, 2, 4];
        roof.TypeId = 922;
        roof.Geometry!.Faces.AddRange([
            new() { Normal = [0, 0.5, -1], OuterVertices = [[9, -2, 2 - drop], [9, 2, 4 - drop], [11, 2, 4 - drop], [11, -2, 2 - drop]] },
            new() { Normal = [0, -1, 0], OuterVertices = [[9, -2, 2 - drop], [11, -2, 2 - drop], [11, -2, 2], [9, -2, 2]] },
            new() { Normal = [0, 1, 0], OuterVertices = [[9, 2, 4 - drop], [9, 2, 4], [11, 2, 4], [11, 2, 4 - drop]] },
        ]);
        var type = new Element
        {
            Id = roof.TypeId,
            SerializedHostTypeLayers = [Layer(0.25), Layer(0.5), Layer(0.25)],
        };
        var doc = Document(view, roof, type);
        doc.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        doc.RawData.UnshadedHiddenLineViews = new HashSet<int> { view.Id };
        var grid = new TfBlockDeserializer.PatternGrid(0, 0, 0, 0, 0.01, [], 0);
        doc.RawData.MaterialPatterns = new Dictionary<int, (int, int, int?)> { [10] = (103, -1, null) };
        doc.RawData.FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
            { [103] = ("Insulation", [grid]) };

        var content = Assert.IsType<ElevationPrinter.ElevationContent>(ElevationPrinter.Collect(doc, "section",
            planeView: view, isDetail: true, cropWindow: (-500, 0, 500, 1400), viewportScale: 20));

        var bands = Assert.IsAssignableFrom<IReadOnlyList<DetailAnnotations.LayerHatch>>(content.LayerHatches);
        Assert.NotEmpty(bands);
        Assert.All(bands, band =>
        {
            Assert.Same(grid, Assert.Single(band.Grids));
            Assert.Equal(0.18, band.PenWidth);
            Assert.Equal(discipline == 4 ? ElevationPrinter.EngineeringHalftone(0) : (PdfColor?)null, band.Color);
        });

        static RvtIO.Internal.RawCompoundStructureLayer Layer(double feet) =>
            new(BitConverter.DoubleToInt64Bits(feet), 1, -1, 10, -1, 0, 1);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 2)]
    public void Collect_SectionShowsRecessedRoofEdgesThroughTheSavedOpening(bool opening, int visibleEdges)
    {
        const int category = (int)BuiltInCategory.OST_Roofs;
        var view = SectionView(923, [0, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        var roof = QuadWall(924, [OnSlope(0, 0), OnSlope(4, 0), OnSlope(4, 4), OnSlope(0, 4)],
            [5 / Math.Sqrt(26), 0, 1 / Math.Sqrt(26)], category);
        var slope = roof.Geometry!.Faces[0];
        slope.PlaneSurface = true;
        if (opening)
            slope.InnerVertices = [[OnSlope(1, 1), OnSlope(1, 3), OnSlope(3, 3), OnSlope(3, 1)]];
        var recess = QuadWall(925, [[-4, 0.5, 2], [-4, 3.5, 2], [-4, 3.5, 2.75], [-4, 0.5, 2.75]],
            [1, 0, 0], category).Geometry!.Faces[0];
        recess.PlaneSurface = true;
        roof.Geometry.Faces.Add(recess);
        var document = Document(view, roof);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        var edges = content.Edges.Where(edge => edge.CategoryId == category && !edge.IsCut
            && Math.Abs(edge.MidDepth - 4 * FeetToMillimetres) < 1e-6).ToList();
        Assert.Equal(visibleEdges, edges.Count);
        Assert.All(edges, edge =>
        {
            Assert.Equal(FeetToMillimetres, Math.Min(edge.X1, edge.X2), 6);
            Assert.Equal(3 * FeetToMillimetres, Math.Max(edge.X1, edge.X2), 6);
            Assert.Equal(edge.Y1, edge.Y2, 6);
        });

        static double[] OnSlope(double y, double z) => [-1 - z / 5, y, z];
    }

    [Fact]
    public void Collect_SplitsObliqueRoofCutAndItsLayersAtTheSavedOpening()
    {
        const int category = (int)BuiltInCategory.OST_Roofs;
        var view = SectionView(923, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, 3);
        double drop = Math.Sqrt(2);
        var roof = QuadWall(924, [Top(9, -2), Top(11, -2), Top(11, 2), Top(9, 2)], [-1, 0, 1], category);
        roof.BoundingBox = [9, -2, 2 - drop, 11, 2, 4];
        roof.TypeId = 925;
        var faces = roof.Geometry!.Faces;
        faces[0].InnerVertices = [[Top(9.5, -0.5), Top(9.5, 0.5), Top(10.5, 0.5), Top(10.5, -0.5)]];
        faces.Add(new()
        {
            Normal = [1, 0, -1],
            PlaneSurface = true,
            OuterVertices = [Bottom(9, -2), Bottom(9, 2), Bottom(11, 2), Bottom(11, -2)],
            InnerVertices = [[Bottom(9.5, -0.5), Bottom(10.5, -0.5), Bottom(10.5, 0.5), Bottom(9.5, 0.5)]],
        });
        faces.AddRange([
            Side([0, -1, 0], (9, -2), (11, -2)),
            Side([0, 1, 0], (11, 2), (9, 2)),
            Side([-1, 0, 0], (9, 2), (9, -2)),
            Side([1, 0, 0], (11, -2), (11, 2)),
            Side([0, 1, 0], (10.5, -0.5), (9.5, -0.5)),
            Side([0, -1, 0], (9.5, 0.5), (10.5, 0.5)),
            Side([1, 0, 0], (9.5, -0.5), (9.5, 0.5)),
            Side([-1, 0, 0], (10.5, 0.5), (10.5, -0.5)),
        ]);
        roof.Geometry.BrepSolids = [new() { IsClosed = true, FaceIndices = [.. Enumerable.Range(0, faces.Count)] }];
        var type = new Element { Id = roof.TypeId, SerializedHostTypeLayers = [Layer(0.25), Layer(0.5), Layer(0.25)] };
        var doc = Document(view, roof, type);
        doc.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        var result = Assert.IsType<ElevationPrinter.ElevationContent>(ElevationPrinter.Collect(doc, "section",
            planeView: view, isDetail: true, cropWindow: (-700, 0, 700, 1400), viewportScale: 20));

        Assert.Equal(2, result.DetailCutFaces!.Count);
        foreach (double fraction in new[] { 0, 0.25, 0.75, 1 })
        {
            double y = (3 - fraction * drop) * FeetToMillimetres;
            bool cut = fraction is 0 or 1;
            var spans = result.Edges.Where(edge => edge.CategoryId == category && edge.IsCut == cut
                && Math.Abs(edge.Y1 - y) < 1e-6 && Math.Abs(edge.Y2 - y) < 1e-6)
                .Select(edge => (Lo: Math.Min(edge.X1, edge.X2), Hi: Math.Max(edge.X1, edge.X2)))
                .OrderBy(span => span.Lo);
            Assert.Collection(spans,
                span => { Assert.Equal(-2 * FeetToMillimetres, span.Lo, 6); Assert.Equal(-0.5 * FeetToMillimetres, span.Hi, 6); },
                span => { Assert.Equal(0.5 * FeetToMillimetres, span.Lo, 6); Assert.Equal(2 * FeetToMillimetres, span.Hi, 6); });
        }

        static double[] Top(double x, double y) => [x, y, x - 7];
        double[] Bottom(double x, double y) => [x, y, x - 7 - drop];
        GeoFace Side(double[] normal, (double X, double Y) a, (double X, double Y) b) => new()
        {
            Normal = normal, PlaneSurface = true,
            OuterVertices = [Top(a.X, a.Y), Bottom(a.X, a.Y), Bottom(b.X, b.Y), Top(b.X, b.Y)],
        };
        static RvtIO.Internal.RawCompoundStructureLayer Layer(double feet) =>
            new(BitConverter.DoubleToInt64Bits(feet), 1, -1, 10, -1, 0, 1);
    }

    [Theory]
    [InlineData(1, 1, false, true, 1)]
    [InlineData(1, 1, true, true, 1)]
    [InlineData(null, 1, false, false, 1)]
    [InlineData(1, 3, false, false, 1)]
    [InlineData(1, 1, false, true, 4)]
    public void Collect_ShapeEditedRoofUsesTheStoredVariableLayerBetweenTheSurfaceAndTheFlatDeck(
        int? variableLayerIndex, double deck, bool opening, bool drawsLayers, int discipline)
    {
        const int category = (int)BuiltInCategory.OST_Roofs;
        var view = SectionView(930, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, 3);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0],
            -3, 0, 3, 6, true);
        var roof = QuadWall(931, [[9, -2, 4], [11, -2, 4], [11, 0, 4], [9, 0, 4]], [0, 0, 1], category);
        roof.TypeId = 932;
        roof.BoundingBox = [9, -2, deck, 11, 2, 5];
        roof.Geometry!.Faces.AddRange([
            new()
            {
                Normal = [0, -0.5, 1],
                OuterVertices = [[9, 0, 4], [11, 0, 4], [11, 2, 5], [9, 2, 5]],
            },
            new()
            {
                Normal = [0, 0, -1],
                OuterVertices = [[9, -2, deck], [9, 2, deck], [11, 2, deck], [11, -2, deck]],
            },
            new()
            {
                Normal = [0, -1, 0],
                OuterVertices = [[9, -2, deck], [11, -2, deck], [11, -2, 4], [9, -2, 4]],
            },
            new()
            {
                Normal = [0, 1, 0],
                OuterVertices = [[9, 2, deck], [9, 2, 5], [11, 2, 5], [11, 2, deck]],
            },
        ]);
        if (opening)
        {
            roof.Geometry!.Faces[0].InnerVertices =
                [[[9.5, -1.25, 4], [9.5, -0.75, 4], [10.5, -0.75, 4], [10.5, -1.25, 4]]];
            roof.Geometry.Faces[2].InnerVertices =
                [[[9.5, -1.25, deck], [10.5, -1.25, deck], [10.5, -0.75, deck], [9.5, -0.75, deck]]];
            foreach (double y in new[] { -1.25, -0.75 })
                roof.Geometry.Faces.Add(new()
                {
                    Normal = [0, y < -1 ? 1 : -1, 0],
                    OuterVertices = [[9.5, y, deck], [10.5, y, deck], [10.5, y, 4], [9.5, y, 4]],
                });
        }
        var type = new Element
        {
            Id = roof.TypeId,
            SerializedVariableLayerIndex = variableLayerIndex,
            SerializedHostTypeLayers = [Layer(0.25, 10, 0), Layer(0.5, 20, 1), Layer(0.75, 30, 2)],
        };
        var doc = Document(view, roof, type);
        doc.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        Add(view, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, discipline);
        doc.RawData.UnshadedHiddenLineViews = new HashSet<int> { view.Id };
        var grid = new TfBlockDeserializer.PatternGrid(0, 0, 0, 0, 0.01, [], 0);
        doc.RawData.MaterialPatterns = new Dictionary<int, (int, int, int?)> { [20] = (103, -1, null) };
        doc.RawData.FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
            { [103] = ("Insulation", [grid]) };

        var content = Assert.IsType<ElevationPrinter.ElevationContent>(
            ElevationPrinter.Collect(doc, "section", planeView: view, viewportScale: 100));

        var bands = content.LayerHatches ?? [];
        Assert.All(bands, band => Assert.Equal(
            discipline == 4 ? ElevationPrinter.EngineeringHalftone(0) : (PdfColor?)null, band.Color));
        var lines = content.Edges.Where(edge => edge.CategoryId == category && !edge.IsCut && edge.FaceA < 0).ToArray();
        if (!drawsLayers)
        {
            Assert.Empty(bands);
            Assert.Empty(lines);
            return;
        }

        Assert.Equal(opening ? 2 : 1, bands.Count);
        double boundary = (deck + 0.75) * FeetToMillimetres;
        Assert.All(bands, band =>
        {
            Assert.Same(grid, Assert.Single(band.Grids));
            Assert.Equal(boundary, band.Polygon.Min(p => p.Y), 6);
        });
        Assert.Equal(4.75 * FeetToMillimetres, bands.Max(band => band.Polygon.Max(p => p.Y)), 6);
        Assert.Equal(opening ? 5 : 3, lines.Length);
        var deckLines = lines.Where(edge => Math.Abs(edge.Y1 - boundary) < 1e-6).ToArray();
        Assert.Equal(opening ? 2 : 1, deckLines.Length);
        Assert.All(deckLines, edge => Assert.Equal(boundary, edge.Y2, 6));
        Assert.Equal((opening ? 3.5 : 4) * FeetToMillimetres,
            deckLines.Sum(edge => Math.Abs(edge.X2 - edge.X1)), 6);
        if (opening)
        {
            const double holeCenter = -FeetToMillimetres;
            Assert.All(bands, band => Assert.False(
                band.Polygon.Min(p => p.X) < holeCenter && band.Polygon.Max(p => p.X) > holeCenter));
            var soffit = content.Edges.Where(edge => edge.IsCut && edge.CategoryId == category
                && Math.Abs(edge.Y1 - deck * FeetToMillimetres) < 1e-6
                && Math.Abs(edge.Y2 - edge.Y1) < 1e-6).ToArray();
            Assert.Equal(2, soffit.Length);
            Assert.Equal(3.5 * FeetToMillimetres, soffit.Sum(edge => Math.Abs(edge.X2 - edge.X1)), 6);
        }

        static RvtIO.Internal.RawCompoundStructureLayer Layer(double width, int material, int index) =>
            new(BitConverter.DoubleToInt64Bits(width), 1, -1, material, -1, index, 1);
    }

    [Theory]
    [InlineData(false, 100, 0.1)]
    [InlineData(true, 20, 0.18)]
    public void Collect_ShapeEditedRoofHatchesItsLayersInADetailWithTheDetailPen(bool isDetail, int scale, double pen)
    {
        const int category = (int)BuiltInCategory.OST_Roofs;
        var view = SectionView(930, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, scale);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, 3);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0],
            -3, 0, 3, 6, true);
        var roof = QuadWall(931, [[9, -2, 4], [11, -2, 4], [11, 0, 4], [9, 0, 4]], [0, 0, 1], category);
        roof.TypeId = 932;
        roof.BoundingBox = [9, -2, 1, 11, 2, 5];
        roof.Geometry!.Faces.AddRange([
            new() { Normal = [0, -0.5, 1], OuterVertices = [[9, 0, 4], [11, 0, 4], [11, 2, 5], [9, 2, 5]] },
            new() { Normal = [0, 0, -1], OuterVertices = [[9, -2, 1], [9, 2, 1], [11, 2, 1], [11, -2, 1]] },
            new() { Normal = [0, -1, 0], OuterVertices = [[9, -2, 1], [11, -2, 1], [11, -2, 4], [9, -2, 4]] },
            new() { Normal = [0, 1, 0], OuterVertices = [[9, 2, 1], [9, 2, 5], [11, 2, 5], [11, 2, 1]] },
        ]);
        var type = new Element
        {
            Id = roof.TypeId,
            SerializedVariableLayerIndex = 1,
            SerializedHostTypeLayers = [Layer(0.25, 10, 0), Layer(0.5, 20, 1), Layer(0.75, 30, 2)],
        };
        var doc = Document(view, roof, type);
        doc.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        var grid = new TfBlockDeserializer.PatternGrid(0, 0, 0, 0, 0.01, [], 0);
        doc.RawData.MaterialPatterns = new Dictionary<int, (int, int, int?)> { [20] = (103, -1, null) };
        doc.RawData.FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
            { [103] = ("Insulation", [grid]) };

        var content = Assert.IsType<ElevationPrinter.ElevationContent>(
            ElevationPrinter.Collect(doc, "section", planeView: view, isDetail: isDetail, viewportScale: scale));

        var band = Assert.Single(content.LayerHatches!);
        Assert.Same(grid, Assert.Single(band.Grids));
        Assert.Equal(pen, band.PenWidth);

        static RvtIO.Internal.RawCompoundStructureLayer Layer(double width, int material, int index) =>
            new(BitConverter.DoubleToInt64Bits(width), 1, -1, material, -1, index, 1);
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    public void Collect_KeepsARoofEdgeOnItsOwnProjectedSlopeBoundary(bool sameRoof, bool isDetail, bool visible)
    {
        const int roofCategory = (int)BuiltInCategory.OST_Roofs;
        var view = SectionView(933, [10, 0, 0]);
        int scale = isDetail ? 20 : 100;
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, scale);
        var far = QuadWall(934, [[6, -2, 3.9], [6, 2, 3.9], [6, 2, 4], [6, -2, 4]],
            [1, 0, 0], roofCategory);
        var slope = QuadWall(935, [[9, -3, 4], [9, 3, 4], [7, 3, 3.8], [7, -3, 3.8]],
            [-0.1, 0, 0.995], roofCategory);
        far.Geometry!.Faces[0].PlaneSurface = true;
        slope.Geometry!.Faces[0].PlaneSurface = true;
        if (sameRoof) far.Geometry.Faces.Add(slope.Geometry.Faces[0]);
        var document = sameRoof ? Document(view, far) : Document(view, far, slope);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };

        var content = ElevationPrinter.Collect(document, "section", planeView: view, viewportScale: scale,
            isDetail: isDetail, cropWindow: isDetail ? (-1200, 0, 1200, 1800) : null)!;
        var projected = content.Edges.Where(edge => edge.CategoryId == roofCategory && !edge.IsCut).ToList();

        if (visible)
        {
            var edge = Assert.Single(projected);
            Assert.Equal(4 * FeetToMillimetres, edge.Y1, 6);
            Assert.Equal(edge.Y1, edge.Y2, 6);
            Assert.Equal(4 * FeetToMillimetres, Math.Abs(edge.X2 - edge.X1), 6);
        }
        else Assert.Empty(projected);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WallSweepTangentsUseTheMiterPlanesOfTheSavedCylinder(bool planarEnd)
    {
        var face = new BrFace
        {
            SurfaceKind = SurfaceKind.Cylinder,
            Cylinder = new CylinderSurface
            {
                Origin = [0, 0, 0], Axis = [0, 1, 0], Ref = [1, 0, 0],
                Radius = 2, UScale = 2, AngleLo = Math.PI, AngleHi = Math.Tau,
                HeightLo = 5, HeightHi = 18, Outer = true,
            },
            Loops = [new() { Coedges =
            [
                End([[-2, 5, 0], [0, 7, 2], [1, planarEnd ? 6 : 7, 1], [2, 5, 0]]),
                new() { Curve = new() { Kind = CurveKind.Line, Lo = 0, Hi = 1 } },
                End([[2, 18, 0], [0, 16, 2], [-2, 18, 0]]),
                new() { Curve = new() { Kind = CurveKind.Line, Lo = 0, Hi = 1 } },
            ] }],
        };

        var tangents = ElevationPrinter.TrimmedSweepTangents(face, new Pt3(1, 0, 0));
        if (!planarEnd)
        {
            Assert.Empty(tangents);
            return;
        }

        var (from, to) = Assert.Single(tangents);
        Assert.Equal(0, from.X, 8);
        Assert.Equal(7, from.Y, 8);
        Assert.Equal(2, from.Z, 8);
        Assert.Equal(0, to.X, 8);
        Assert.Equal(16, to.Y, 8);
        Assert.Equal(2, to.Z, 8);

        static MeshCoedge End(double[][] control) => new()
        {
            UvStart = [Math.PI, 0], UvEnd = [Math.Tau, 0],
            Curve = new()
            {
                Kind = CurveKind.Nurbs, Lo = 0, Hi = 1,
                Nurbs = new() { Degree = 2, Knots = control.Length == 4 ? [0, 0, 0, 0.5, 1, 1, 1] : [0, 0, 0, 1, 1, 1],
                    ControlPoints = control },
            },
        };
    }

    [Theory]
    [InlineData(true, 1, 50, 3, 4)]
    [InlineData(true, -1, 50, 3, 0)]
    [InlineData(false, 1, 50, 3, 0)]
    [InlineData(true, 1, 100, 3, 4)]
    [InlineData(true, 1, 100, 2, 0)]
    [InlineData(false, 1, 100, 3, 0)]
    public void Collect_JoinsVerifiedRoofLayersAtTheRidgeOfAFineSection(bool opaque, double rise,
        int scale, int detail, int count)
    {
        var view = SectionView(930, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, scale);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, detail);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0],
            -3, 0, 3, 5, true);
        double drop = Math.Sqrt(1.25);
        double peak = 3 + rise;
        int category = (int)BuiltInCategory.OST_Roofs;
        var roof = QuadWall(931, [[9, -2, 3], [11, -2, 3], [11, 0, peak], [9, 0, peak]],
            [0, -rise / 2, 1], category);
        roof.TypeId = 932;
        roof.BoundingBox = [9, -2, Math.Min(3, peak) - drop, 11, 2, Math.Max(3, peak)];
        roof.Geometry!.Faces.AddRange([
            new()
            {
                Normal = [0, rise / 2, 1],
                OuterVertices = [[9, 0, peak], [11, 0, peak], [11, 2, 3], [9, 2, 3]],
            },
            new()
            {
                Normal = [0, rise / 2, -1],
                OuterVertices = [[9, -2, 3 - drop], [9, 0, peak - drop], [11, 0, peak - drop], [11, -2, 3 - drop]],
            },
            new()
            {
                Normal = [0, -rise / 2, -1],
                OuterVertices = [[9, 0, peak - drop], [9, 2, 3 - drop], [11, 2, 3 - drop], [11, 0, peak - drop]],
            },
            new()
            {
                Normal = [0, -1, 0],
                OuterVertices = [[9, -2, 3 - drop], [11, -2, 3 - drop], [11, -2, 3], [9, -2, 3]],
            },
            new()
            {
                Normal = [0, 1, 0],
                OuterVertices = [[9, 2, 3 - drop], [9, 2, 3], [11, 2, 3], [11, 2, 3 - drop]],
            },
        ]);
        var type = new Element
        {
            Id = roof.TypeId,
            SerializedHostTypeLayers =
            [
                new(BitConverter.DoubleToInt64Bits(0.25), 1, -1, 10, -1, 0, 1),
                new(BitConverter.DoubleToInt64Bits(0.5), 1, -1, 20, -1, 1, 1),
                new(BitConverter.DoubleToInt64Bits(0.25), 1, -1, 30, -1, 2, 1),
            ],
        };
        var doc = Document(view, roof, type);
        if (opaque) doc.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        var grid = new TfBlockDeserializer.PatternGrid(0, 0, 0, 0, 0.01, [], 0);
        doc.RawData.MaterialPatterns = new Dictionary<int, (int, int, int?)> { [20] = (103, -1, null) };
        doc.RawData.FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
            { [103] = ("Roof core", [grid]) };

        var content = Assert.IsType<ElevationPrinter.ElevationContent>(
            ElevationPrinter.Collect(doc, "section", planeView: view, viewportScale: scale));

        var lines = content.Edges.Where(edge => edge.CategoryId == category && !edge.IsCut && edge.FaceA < 0)
            .OrderByDescending(edge => Math.Max(edge.Y1, edge.Y2)).ToArray();
        Assert.Equal(count, lines.Length);
        Assert.Equal(count > 0 ? 1 : 0, content.DetailCutFaces?.Count ?? 0);
        var bands = content.LayerHatches ?? [];
        Assert.Equal(count > 0 ? 2 : 0, bands.Count);
        if (count > 0)
        {
            var left = Assert.Single(bands, band => band.Polygon.Any(point => point.X < -1e-6));
            var right = Assert.Single(bands, band => band.Polygon.Any(point => point.X > 1e-6));
            Assert.Equal(0, left.Polygon.Max(point => point.X), 6);
            Assert.Equal(0, right.Polygon.Min(point => point.X), 6);
            Assert.All(bands, band =>
            {
                Assert.Same(grid, Assert.Single(band.Grids));
                var depths = band.Polygon.Select(point =>
                    (peak * FeetToMillimetres - 0.5 * Math.Abs(point.X) - point.Y) / drop).ToArray();
                Assert.Equal(0.25 * FeetToMillimetres, depths.Min(), 6);
                Assert.Equal(0.75 * FeetToMillimetres, depths.Max(), 6);
            });
        }
        for (int i = 0; i < lines.Length; i++)
        {
            var edge = lines[i];
            double layerDepth = (i < 2 ? 0.25 : 0.75) * drop;
            var ridge = edge.Y1 > edge.Y2 ? (edge.X1, edge.Y1) : (edge.X2, edge.Y2);
            Assert.Equal(0, ridge.Item1, 6);
            Assert.Equal((peak - layerDepth) * FeetToMillimetres, ridge.Item2, 6);
            Assert.Equal(2 * FeetToMillimetres, Math.Max(Math.Abs(edge.X1), Math.Abs(edge.X2)), 6);
        }
        if (count > 0)
        {
            Assert.Equal(2, lines.Count(edge => Math.Abs(Math.Min(edge.X1, edge.X2) + 2 * FeetToMillimetres) < 1e-6));
            Assert.Equal(2, lines.Count(edge => Math.Abs(Math.Max(edge.X1, edge.X2) - 2 * FeetToMillimetres) < 1e-6));
        }
    }

    [Theory]
    [InlineData(50, 3, true, true, true)]
    [InlineData(50, 3, true, false, false)]
    [InlineData(50, 3, false, true, false)]
    [InlineData(100, 3, true, true, true)]
    [InlineData(100, 3, true, false, false)]
    [InlineData(100, 3, false, true, false)]
    [InlineData(100, 2, true, true, false)]
    public void Collect_HatchesAClosedUniformPrecastStairCut(
        int scale, int detailLevel, bool closed, bool uniform, bool hatched)
    {
        var view = SectionView(940, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, scale);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, detailLevel);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0],
            -2, 0, 2, 5, true);
        var stair = QuadWall(941, [[9, -1, 1], [11, -1, 1], [11, -1, 2], [9, -1, 2]], [0, -1, 0],
            (int)BuiltInCategory.OST_Stairs);
        var faces = stair.Geometry!.Faces;
        faces[0].RenderStyleId = 100;
        faces.AddRange([
            new() { Normal = [0, 1, 0], RenderStyleId = 100,
                OuterVertices = [[9, 1, 1], [9, 1, 2], [11, 1, 2], [11, 1, 1]] },
            new() { Normal = [0, 0, -1], RenderStyleId = 100,
                OuterVertices = [[9, -1, 1], [9, 1, 1], [11, 1, 1], [11, -1, 1]] },
        ]);
        if (closed)
            faces.Add(new() { Normal = [0, 0, 1], RenderStyleId = uniform ? 100 : 101,
                OuterVertices = [[9, -1, 2], [11, -1, 2], [11, 1, 2], [9, 1, 2]] });

        var doc = Document(view, stair);
        doc.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        doc.RawData.OpaqueViewsWithSurfacePatterns = new HashSet<int> { view.Id };
        doc.RawData.GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
        {
            [1] = ((int)BuiltInCategory.OST_FillPatterns, -1, 1, 1, 0, 0),
        };
        doc.RawData.PenWidthTable = (new Dictionary<int, double[]> { [100] = [0.12 / FeetToMillimetres] }, []);
        var grid = new TfBlockDeserializer.PatternGrid(0, 0, 0, 0, 0.01, [0.001, 0.003], 0);
        doc.RawData.MaterialPatterns = new Dictionary<int, (int, int, int?)> { [100] = (102, -1, null) };
        doc.RawData.FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
            { [102] = ("Precast", [grid]) };

        var content = Assert.IsType<ElevationPrinter.ElevationContent>(
            ElevationPrinter.Collect(doc, "section", planeView: view, viewportScale: scale));

        if (!hatched)
        {
            Assert.Empty(content.LayerHatches ?? []);
            return;
        }

        var fill = Assert.Single(content.LayerHatches!);
        Assert.Same(grid, Assert.Single(fill.Grids));
        if (scale == 100) Assert.Equal(0.12, fill.PenWidth!.Value, 8);
        Assert.Equal(-FeetToMillimetres, fill.Polygon.Min(p => p.X), 6);
        Assert.Equal(FeetToMillimetres, fill.Polygon.Max(p => p.X), 6);
        Assert.Equal(FeetToMillimetres, fill.Polygon.Min(p => p.Y), 6);
        Assert.Equal(2 * FeetToMillimetres, fill.Polygon.Max(p => p.Y), 6);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Collect_ClipsProjectedRailsBehindVerifiedStairCutsInFineSections(bool closed, bool callout)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, callout ? 20 : 50);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, 3);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -2, -1, 2, 4, true);
        view.SectionViewerId = 905;
        var geometry = ZoneBox(1, 2, -1, 1);
        geometry.BrepSolids = [new() { IsClosed = closed, FaceIndices = [.. Enumerable.Range(0, geometry.Faces.Count)] }];
        geometry.Faces.Add(new()
        {
            OuterVertices = [[10, -0.75, 1.4], [9.75, -0.25, 1.4], [9.75, -0.25, 1.6], [10, -0.75, 1.6]],
            Normal = [2 / Math.Sqrt(5), 1 / Math.Sqrt(5), 0], PlaneSurface = true,
        });
        var stairs = new Element { Id = 901, CategoryId = (int)BuiltInCategory.OST_Stairs, Geometry = geometry };
        var railing = QuadWall(902, [[9.75, 0, 0], [9.75, 0.25, 0], [9.75, 0.25, 3], [9.75, 0, 3]],
            [1, 0, 0], (int)BuiltInCategory.OST_StairsRailing);
        Assert.Single(railing.Geometry!.Faces).PlaneSurface = true;
        var document = Document(view, stairs, railing);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        if (callout)
            document.RawData.SectionViews = new Dictionary<int, (int, double, IReadOnlyList<double[]>?)>
            {
                [905] = (899, 0.02, null),
            };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;
        var spans = content.Edges.Where(edge => edge.CategoryId == railing.CategoryId && edge.X1 == 0 && edge.X2 == 0)
            .Select(edge => (From: Math.Min(edge.Y1, edge.Y2) / FeetToMillimetres,
                To: Math.Max(edge.Y1, edge.Y2) / FeetToMillimetres)).OrderBy(span => span.From).ToArray();
        bool projectedTread = content.Edges.Any(edge => !edge.IsCut && edge.CategoryId == stairs.CategoryId
            && Math.Abs(edge.Y1 - 1.4 * FeetToMillimetres) < 1e-6
            && Math.Abs(edge.Y2 - edge.Y1) < 1e-6);
        Assert.Equal(!closed, projectedTread);
        if (closed)
        {
            Assert.Single(content.DetailCutFaces!);
            Assert.Equal(new[] { (0d, 1d), (2d, 3d) },
                spans.Select(span => (Math.Round(span.From, 6), Math.Round(span.To, 6))));
        }
        else
        {
            Assert.Empty(content.DetailCutFaces ?? []);
            Assert.Equal(new[] { (0d, 3d) }, spans);
        }
    }

    [Theory]
    [InlineData(BuiltInCategory.OST_Ceilings, true)]
    [InlineData(BuiltInCategory.OST_Ceilings, false)]
    [InlineData(BuiltInCategory.OST_CurtainWallMullions, true)]
    public void Collect_ClipsAProjectedWallBehindACeilingOrMullionCut(BuiltInCategory category, bool closed)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, 3);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -2, -1, 2, 4, true);
        var geometry = ZoneBox(1, 2, -1, 1);
        geometry.BrepSolids = [new() { IsClosed = closed, FaceIndices = [.. Enumerable.Range(0, geometry.Faces.Count)] }];
        var foreground = new Element { Id = 901, CategoryId = (int)category, Geometry = geometry };
        var wall = QuadWall(902, [[9.75, 0, 0], [9.75, 0.25, 0], [9.75, 0.25, 3], [9.75, 0, 3]], [1, 0, 0]);
        Assert.Single(wall.Geometry!.Faces).PlaneSurface = true;
        var document = Document(view, foreground, wall);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        var spans = content.Edges.Where(edge => edge.CategoryId == wall.CategoryId && edge.X1 == 0 && edge.X2 == 0)
            .Select(edge => (From: Math.Round(Math.Min(edge.Y1, edge.Y2) / FeetToMillimetres, 6),
                To: Math.Round(Math.Max(edge.Y1, edge.Y2) / FeetToMillimetres, 6)))
            .OrderBy(span => span.From);
        Assert.Equal(closed ? new[] { (0d, 1d), (2d, 3d) } : new[] { (0d, 3d) }, spans);
        Assert.Equal(closed ? 1 : 0, content.DetailCutFaces?.Count ?? 0);
    }

    [Theory]
    [InlineData(true, true, 0, true)]
    [InlineData(false, true, 0, false)]
    [InlineData(true, true, -0.25, false)]
    [InlineData(true, false, 0, false)]
    public void Collect_ClipsTheCoplanarFloorSideThroughAnOpaqueWall(
        bool opaque, bool oblique, double wallOffset, bool clipsFloor)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 50);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, 3);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -1, -1, 5, 4, true);
        double Depth(double y) => oblique ? 10 - y : 9;
        double[] normal = oblique ? [Math.Sqrt(0.5), Math.Sqrt(0.5), 0] : [1, 0, 0];
        var floor = QuadWall(901, [[Depth(0), 0, 1], [Depth(4), 4, 1], [Depth(4), 4, 2], [Depth(0), 0, 2]],
            normal, (int)BuiltInCategory.OST_Floors);
        var wall = QuadWall(902, [[Depth(1) + wallOffset, 1, 0], [Depth(3) + wallOffset, 3, 0],
            [Depth(3) + wallOffset, 3, 3], [Depth(1) + wallOffset, 1, 3]], normal);
        Assert.Single(floor.Geometry!.Faces).PlaneSurface = true;
        Assert.Single(wall.Geometry!.Faces).PlaneSurface = true;
        var document = Document(view, floor, wall);
        if (opaque) document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };

        var content = Assert.IsType<ElevationPrinter.ElevationContent>(
            ElevationPrinter.Collect(document, "section", planeView: view));
        var spans = content.Edges.Where(edge => edge.CategoryId == floor.CategoryId && !edge.IsCut
                && Math.Abs(edge.Y1 - FeetToMillimetres) < 1e-6 && Math.Abs(edge.Y2 - edge.Y1) < 1e-6)
            .Select(edge => (Start: Math.Round(Math.Min(edge.X1, edge.X2) / FeetToMillimetres, 6),
                End: Math.Round(Math.Max(edge.X1, edge.X2) / FeetToMillimetres, 6)))
            .OrderBy(span => span.Start);
        Assert.Equal(clipsFloor ? [(0d, 1d), (3d, 4d)] : new[] { (0d, 4d) }, spans);
    }

    [Theory]
    [InlineData(10, 3, true)]
    [InlineData(10, 1, false)]
    [InlineData(13, 3, false)]
    public void Collect_HatchesTheClosedCutOfASingleLayerWall(double planeX, int detailLevel, bool expected)
    {
        var view = SectionView(900, [planeX, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, detailLevel);
        view.ViewCrop = new ViewCropFrame(planeX, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0],
            -5, -1, 5, 5, true);
        var wall = new Element
        {
            Id = 901, TypeId = 902, CategoryId = (int)BuiltInCategory.OST_Walls,
            Geometry = ZoneBox(0, 3, -0.5, 0.5), BoundingBox = [8, -0.5, 0, 12, 0.5, 3],
        };
        var type = new Element
        {
            Id = 902,
            SerializedHostTypeLayers = [new(BitConverter.DoubleToInt64Bits(1), 1, -1, 700, -1, 0, 1)],
        };
        var doc = Document(view, wall, type);
        doc.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        doc.RawData.OpaqueViewsWithSurfacePatterns = new HashSet<int> { view.Id };
        var grid = new TfBlockDeserializer.PatternGrid(0, 0, 0, 0, 0.01, [0.0025, 0.0275], 0);
        doc.RawData.MaterialPatterns = new Dictionary<int, (int, int, int?)> { [700] = (703, -1, null) };
        doc.RawData.MaterialCutPatternColors = new Dictionary<int, int> { [700] = 0x787878 };
        doc.RawData.FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
            { [703] = ("Concrete", [grid]) };

        var content = Assert.IsType<ElevationPrinter.ElevationContent>(ElevationPrinter.Collect(doc, "section", planeView: view));

        if (expected)
        {
            var hatch = Assert.Single(content.LayerHatches!);
            Assert.Same(grid, Assert.Single(hatch.Grids));
            Assert.Equal(3 * FeetToMillimetres * FeetToMillimetres, Math.Abs(PlanPrinter.SignedArea(hatch.Polygon)), 6);
            Assert.Equal(new PdfColor(120 / 255d, 120 / 255d, 120 / 255d), hatch.Color);
        }
        else
            Assert.Empty(content.LayerHatches ?? []);
    }

    [Theory]
    [InlineData(BuiltInCategory.OST_Walls, 1, 3, false, 3)]
    [InlineData(BuiltInCategory.OST_Walls, 8, 3, true, 3)]
    [InlineData(BuiltInCategory.OST_Walls, 8, 1, true, 0)]
    [InlineData(BuiltInCategory.OST_Floors, 1, 2, false, 4)]
    [InlineData(BuiltInCategory.OST_Floors, 8, 3, true, 4)]
    [InlineData(BuiltInCategory.OST_Floors, 8, 1, true, 0)]
    public void Collect_HatchesTheSingleLayerCutOfAnUnshadedFineSection(
        BuiltInCategory category, int discipline, int detailLevel, bool halftone, int areaInSquareFeet)
    {
        const int material = 700, pattern = 703;
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 50);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, detailLevel);
        Add(view, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, discipline);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -5, -5, 5, 5, true);
        bool wall = category == BuiltInCategory.OST_Walls;
        var host = new Element
        {
            Id = 901, TypeId = 902, CategoryId = (int)category,
            Geometry = wall ? ZoneBox(0, 3, -0.5, 0.5) : ZoneBox(-1, 0, -2, 2),
            BoundingBox = wall ? [8, -0.5, 0, 12, 0.5, 3] : [8, -2, -1, 12, 2, 0],
        };
        foreach (var face in host.Geometry.Faces) face.RenderStyleId = material;
        var type = new Element
        {
            Id = 902,
            SerializedHostTypeLayers = [new(BitConverter.DoubleToInt64Bits(1), 1, -1, material, -1, 0, 1)],
        };
        var doc = Document(view, host, type);
        var grid = new TfBlockDeserializer.PatternGrid(0, 0, 0, 0, 0.01, [0.0025, 0.0275], 0);
        doc.RawData.MaterialPatterns = new Dictionary<int, (int, int, int?)> { [material] = (pattern, -1, null) };
        doc.RawData.MaterialCutPatternColors = new Dictionary<int, int> { [material] = 0x0000ff };
        doc.RawData.FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
            { [pattern] = ("Concrete", [grid]) };

        var content = Assert.IsType<ElevationPrinter.ElevationContent>(ElevationPrinter.Collect(doc, "section", planeView: view));

        if (areaInSquareFeet == 0)
        {
            Assert.Empty(content.LayerHatches ?? []);
            return;
        }

        var hatch = Assert.Single(content.LayerHatches!);
        Assert.Same(grid, Assert.Single(hatch.Grids));
        Assert.Equal(areaInSquareFeet * FeetToMillimetres * FeetToMillimetres,
            Math.Abs(PlanPrinter.SignedArea(hatch.Polygon)), 6);
        // A halftoned view keeps a third of the pattern colour.
        Assert.Equal(halftone ? new PdfColor(1, 2d / 3, 2d / 3) : new PdfColor(1, 0, 0), hatch.Color);
    }

    [Fact]
    public void AddLayerLines_SubdividesAWallPairByItsTypeStack()
    {
        // An asymmetric stack (20/100/10 mm, total 130) between two parallel chords: the source-face normal
        // decides the side — face A looks at face B, so the stack starts at the interior face and runs mirrored,
        // drawing the boundaries at x = 10 and x = 110. Both lines ink thin, like projection edges.
        static RvtIO.Internal.RawCompoundStructureLayer Layer(double millimetres) => new(
            BitConverter.DoubleToInt64Bits(millimetres / 304.8), 1, -1, 700, -1, 0, 1);
        var type = new Element
        {
            Id = 10,
            CategoryId = (int)BuiltInCategory.OST_Walls,
            SerializedHostTypeLayers = [Layer(20), Layer(100), Layer(10)],
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo { Elements = { type } });
        var raw = new List<(double X1, double Y1, double X2, double Y2,
            double Nx, double Ny, double Nz, int TypeId, int CategoryId, double Depth)>
        {
            (0, 0, 0, 1000, -1, 0, 0, 10, (int)BuiltInCategory.OST_Walls, 0),
            (130, 0, 130, 1000, 1, 0, 0, 10, (int)BuiltInCategory.OST_Walls, 0),
        };
        var output = new List<ElevationPrinter.CollectedEdge>();

        ElevationPrinter.AddLayerLines(raw, document, output,
            [0, 1, 0], [1, 0, 0], [0, 0, 1], 0, 0, 0, 0);

        Assert.Equal(2, output.Count);
        var xs = output.Select(edge => (edge.X1 + edge.X2) / 2).OrderBy(x => x).ToList();
        Assert.Equal(10, xs[0], 1);
        Assert.Equal(110, xs[1], 1);
        Assert.All(output, edge => Assert.False(edge.IsCut));
        Assert.All(output, edge => Assert.Equal(0, edge.Y1, 1));
        Assert.All(output, edge => Assert.Equal(1000, edge.Y2, 1));
    }

    [SkippableFact]
    public void SampleFile_WallSectionDetailsHaveLayerLines()
    {
        // The 1:20 wall section draws every layer boundary of its walls, not just the two outer faces: a thin
        // wall edge must stand strictly between two parallel cut wall edges less than 400 mm apart.
        string? path = TestFiles.TryFind("Test_2022.rvt") ?? TestFiles.TryFind("rac_basic_sample_project.rvt");
        if (path == null) throw new SkipException("Private fixture 'Test_2022.rvt' is not available.");
        var document = RvtDocument.Open(path);
        var view = document.Elements.FirstOrDefault(e => e.CategoryId == (int)BuiltInCategory.OST_Views
            && e.Name == "Typ. Wall Section");
        Assert.NotNull(view);

        var content = ElevationPrinter.Collect(document, "section", false, view);

        Assert.NotNull(content);
        var cuts = content!.Edges.Where(edge => edge.IsCut
            && edge.CategoryId == (int)BuiltInCategory.OST_Walls
            && Math.Abs(edge.X2 - edge.X1) < 0.5
            && Math.Abs(edge.Y2 - edge.Y1) > 50).ToList();
        var thins = content.Edges.Where(edge => !edge.IsCut
            && edge.CategoryId == (int)BuiltInCategory.OST_Walls
            && Math.Abs(edge.X2 - edge.X1) < 0.5
            && Math.Abs(edge.Y2 - edge.Y1) > 50).ToList();
        static bool Between(
            ElevationPrinter.CollectedEdge thin,
            List<ElevationPrinter.CollectedEdge> cuts)
        {
            for (int i = 0; i < cuts.Count; i++)
                for (int j = 0; j < cuts.Count; j++)
                {
                    if (i == j) continue;
                    double lo = Math.Min(cuts[i].X1, cuts[j].X1), hi = Math.Max(cuts[i].X1, cuts[j].X1);
                    if (hi - lo > 400 || hi - lo < 5) continue;
                    if (thin.X1 > lo + 1 && thin.X1 < hi - 1) return true;
                }
            return false;
        }
        Assert.Contains(thins, thin => Between(thin, cuts));
    }

    [Fact]
    public void Collect_TagsCutEdgesWithTheirCategory()
    {
        // A railing slat straddling the section plane: the cut edge carries the railing category, so it
        // inks with the railing cut pen (0.25 mm at 1:20) rather than the wall cut pen (0.35 mm).
        var view = SectionView(900, [10, 0, 5]);
        var document = Document(
            QuadWall(601, [[8, 0, 0], [12, 0, 3], [12, 4, 3], [8, 4, 0]], [-0.6, 0, 0.8],
                (int)BuiltInCategory.OST_StairsRailing),
            view);

        var content = ElevationPrinter.Collect(document, "section", false, view, null)!;

        Assert.NotNull(content);
        var cut = Assert.Single(content!.Edges, e => e.IsCut);
        Assert.Equal((int)BuiltInCategory.OST_StairsRailing, cut.CategoryId);
        Assert.All(content.Edges, e => Assert.Equal((int)BuiltInCategory.OST_StairsRailing, e.CategoryId));
    }

    [SkippableFact]
    public void SampleFile_StairDetailKeepsGridsAndInCropLevels()
    {
        // The reference draws grid bubbles across the Main Stair Detail and exactly the three level
        // bands whose height falls in its crop (Level 1, Ceiling, Level 2); DrawContent height-clips
        // the rest, so only the in-crop ones can ink.
        string? path = TestFiles.TryFind("Test_2022.rvt");
        if (path == null) throw new SkipException("Private fixture 'Test_2022.rvt' is not available.");
        var document = RvtDocument.Open(path);
        var view = document.Elements.FirstOrDefault(e =>
            e.CategoryId == (int)BuiltInCategory.OST_Views && e.Name == "Main Stair Detail");
        Assert.NotNull(view);

        var content = ElevationPrinter.Collect(document, "section", false, view, null);

        Assert.NotNull(content);
        Assert.NotEmpty(content!.Grids);
        var crop = view!.ViewCrop;
        Assert.NotNull(crop);
        Assert.True(crop!.Active);
        Assert.True(view.ViewAnnotationCropActive);
        Assert.NotNull(view.ViewAnnotationCrop);
        var (_, right, top, _) = view.ViewAnnotationCrop.Value;
        var (x0, y0, x1, y1) = SheetComposer.CropContentRect(crop);
        const int scale = 20;
        var levels = content.Levels.Where(level => level.Y >= y0 && level.Y <= y1).ToList();
        Assert.Equal(3, levels.Count);
        Assert.All(levels, level => Assert.Equal(x1 + right * FeetToMillimetres * scale,
            content.NativeLevels![level.Y].HeadX, 6));
        var grids = content.Grids.Where(grid => grid.X >= x0 && grid.X <= x1).ToList();
        Assert.Equal(new[] { "C", "B", "A" }, grids.Select(grid => grid.Name));
        Assert.All(grids, grid => Assert.Equal(y1 + top * FeetToMillimetres * scale,
            content.NativeGrids![grid.X].Top, 6));
    }

    [SkippableFact]
    public void SampleFile_StairSectionUsesUncroppedGridEnvelope()
    {
        string? path = TestFiles.TryFind("Test_2022.rvt");
        if (path == null) throw new SkipException("Private fixture 'Test_2022.rvt' is not available.");
        var document = RvtDocument.Open(path);
        var view = Assert.Single(document.Elements, e => e.Name == "Stair Section" && e.ViewCrop != null);
        Assert.False(view.ViewAnnotationCropActive);
        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;
        var grids = content.Grids.Where(grid => grid.Name is "A" or "B" or "C").ToList();
        Assert.Equal(3, grids.Count);
        foreach (var (x, name) in grids)
        {
            var grid = Assert.Contains(x, content.NativeGrids!);
            var plane = Assert.Single(document.Elements, e => e.CategoryId == (int)BuiltInCategory.OST_Grids
                && e.Name == name).GridPlane!;
            double envelopeTop = (plane.Origin[2] + plane.Envelope[3]) * FeetToMillimetres;
            Assert.Equal(envelopeTop, grid.Top + 2 * grid.Radius * 50, 6);
        }
    }

    private static RvtDocument Document(params Element[] elements) =>
        RvtDocument.FromInfo(new RevitFileInfo { Elements = elements.ToList() });

    [Fact]
    public void Views_ListsCompassElevationsWithTheirScale()
    {
        var document = Document(
            ElevationView(400, "South", 100), ElevationView(401, "Longitudinal Section", 100),
            new Element { Id = 402, CategoryId = (int)BuiltInCategory.OST_Views });

        var views = ElevationPrinter.Views(document);

        // The plan view is not an elevation; the section is one (projected along the short axis). The list is sorted by
        // name, so the views are found by id.
        Assert.Equal(2, views.Count);
        ElevationView south = Assert.Single(views.Where(view => view.ViewId == 400));
        Assert.Equal("south", south.Direction);
        Assert.Equal(100, south.Scale);
        ElevationView section = Assert.Single(views.Where(view => view.ViewId == 401));
        Assert.Equal("section", section.Direction);
    }

    [Fact]
    public void Collect_ProjectsTheVerticalFaceOnTheViewPlane()
    {
        var document = Document(WallWithFace(600));

        var content = ElevationPrinter.Collect(document, "south");

        Assert.NotNull(content);
        Assert.Single(content!.Faces);
        Assert.Equal(0, content.MinX, 3);
        Assert.Equal(4 * FeetToMillimetres, content.MaxX, 3);
        Assert.Equal(0, content.MinY, 3);
        Assert.Equal(3 * FeetToMillimetres, content.MaxY, 3);
        Assert.True(content.Faces[0].Outline);
    }

    [Theory]
    [InlineData("south")]
    [InlineData("section")]
    public void Collect_ClipsPlacedPlantingAtTheViewPlaneAndKeepsSmallFacets(string direction)
    {
        var view = new Element
        {
            Id = 900, ViewOrigin = [0, 0, 0], ViewDirection = [0, 1, 0],
            ViewHorizontalDirection = [1, 0, 0], ViewVerticalDirection = [0, 0, 1],
        };
        int planting = (int)BuiltInCategory.OST_Planting;
        var planted = QuadWall(600, [[0, -1, 1], [2, 1, 1], [2, 1, 1.5]], [0, -1, 0], planting);
        var outside = QuadWall(601, [[1, -2, 1], [3, -2, 1], [3, -2, 1.5]], [0, -1, 0], planting);
        var family = QuadWall(602, [[1, 1, 1], [3, 1, 1], [3, 1, 1.5]], [0, -1, 0], planting);
        family.SerializedOwnElementClassId = 1829;
        var document = Document(view, WallWithFace(603), planted, outside, family);

        var content = ElevationPrinter.Collect(document, direction, planeView: view)!;
        var ring = Assert.Single(content.SiteSilhouettes!);
        Assert.Equal(4, ring.Count);
        Assert.Equal(FeetToMillimetres, ring.Min(point => point.X), 6);
        Assert.Equal(2 * FeetToMillimetres, ring.Max(point => point.X), 6);
        Assert.InRange(PlanPrinter.SignedArea(ring), 1, 499_999);
    }

    [Theory]
    [InlineData(true, true, 1, true)]
    [InlineData(true, true, -0.5, false)]
    [InlineData(true, false, 1, false)]
    [InlineData(false, true, 1, false)]
    public void Collect_KeepsAnRpcProxyWhenItsSavedExtentReachesTheView(
        bool rpc, bool savedExtent, double maxDepth, bool visible)
    {
        const int planting = (int)BuiltInCategory.OST_Planting;
        var view = new Element
        {
            Id = 900, ViewOrigin = [0, 0, 0], ViewDirection = [0, 1, 0],
            ViewHorizontalDirection = [1, 0, 0], ViewVerticalDirection = [0, 0, 1],
        };
        var tree = QuadWall(601, [[2, -1, 1], [4, -1, 1], [4, -1, 2]], [0, -1, 0], planting);
        tree.Geometry!.Faces[0].PolygonMesh = true;
        tree.InstanceOriginXY = (2.5, -1);
        tree.BoundingBox = [2, -3, 1, 4, maxDepth, 2];
        tree.BoundingBoxIsHeaderOutline = savedExtent;
        var type = new Element { Id = 903, CategoryId = planting, NativeIsSymbol = true };
        if (rpc) Add(type, BuiltInParameter.RENDER_RPC_FILENAME, StorageType.String, "RPC tree");
        tree.TypeId = type.Id;

        var document = Document(view, WallWithFace(602), tree, type);
        document.RawData.OpaqueViewsWithSurfacePatterns = new HashSet<int> { view.Id };
        var content = ElevationPrinter.Collect(document, "south", planeView: view)!;

        if (visible)
        {
            var ring = Assert.Single(content.SiteSilhouettes!);
            Assert.Equal(3, ring.Count);
            Assert.Equal(FeetToMillimetres * FeetToMillimetres, PlanPrinter.SignedArea(ring), 6);
            Assert.Equal(3, Assert.IsAssignableFrom<IReadOnlyList<ElevationPrinter.CollectedEdge>>(
                content.SiteOutlines).Count(edge => edge.CategoryId == planting));
        }
        else
        {
            Assert.Null(content.SiteSilhouettes);
            Assert.Null(content.SiteOutlines);
        }
    }

    [Theory]
    [InlineData("south", 0.2, true, 0)]
    [InlineData("south", -0.2, true, 0)]
    [InlineData("south", 0.2, false, 1)]
    [InlineData("section", 0.2, true, 1)]
    public void Collect_ProjectsTheWholeRpcPlantWhenItsSavedOutlineReachesAnElevation(
        string direction, double insertionDepth, bool savedOutline, double expectedLeft)
    {
        const int planting = (int)BuiltInCategory.OST_Planting;
        var view = new Element
        {
            Id = 900, ViewOrigin = [0, 0, 0], ViewDirection = [0, 1, 0],
            ViewHorizontalDirection = [1, 0, 0], ViewVerticalDirection = [0, 0, 1],
        };
        var tree = QuadWall(601, [[0, -1, 1], [2, 1, 1], [2, 1, 2]], [1, -1, 0], planting);
        tree.Geometry!.Faces[0].PolygonMesh = true;
        tree.InstanceOriginXY = (0, insertionDepth);
        tree.BoundingBox = [0, -1, 1, 2, 1, 2];
        tree.BoundingBoxIsHeaderOutline = savedOutline;
        var type = new Element { Id = 903, CategoryId = planting, NativeIsSymbol = true };
        Add(type, BuiltInParameter.RENDER_RPC_FILENAME, StorageType.String, "RPC tree");
        tree.TypeId = type.Id;
        var wall = QuadWall(602, [[5, 4, 0], [9, 4, 0], [9, 4, 3], [5, 4, 3]], [0, -1, 0]);
        var document = Document(view, wall, tree, type);
        document.RawData.OpaqueViewsWithSurfacePatterns = new HashSet<int> { view.Id };

        var content = ElevationPrinter.Collect(document, direction, planeView: view)!;

        var ring = Assert.Single(content.SiteSilhouettes!);
        Assert.Equal(expectedLeft * FeetToMillimetres, ring.Min(point => point.X), 6);
        var strokes = content.SiteOutlines!.Where(edge => edge.CategoryId == planting);
        Assert.Equal(expectedLeft * FeetToMillimetres, strokes.Min(edge => Math.Min(edge.X1, edge.X2)), 6);
    }

    [Theory]
    [InlineData(true, 1, false, true)]
    [InlineData(false, 1, false, false)]
    [InlineData(true, -1, false, false)]
    [InlineData(true, -1, true, true)]
    public void Collect_CrossingOffscreenRpcCastsShadowOnEligiblePlanting(
        bool rpcReceiver, double insertionDepth, bool hasSavedOutline, bool expectsShadow)
    {
        const int planting = (int)BuiltInCategory.OST_Planting;
        var view = new Element
        {
            Id = 900, ViewOrigin = [0, 0, 0], ViewDirection = [0, 1, 0],
            ViewHorizontalDirection = [1, 0, 0], ViewVerticalDirection = [0, 0, 1],
        };
        var type = new Element { Id = 903, CategoryId = planting, NativeIsSymbol = true };
        Add(type, BuiltInParameter.RENDER_RPC_FILENAME, StorageType.String, "RPC tree");

        var receiver = QuadWall(601, [[1, 1, 2], [3, 1, 2], [1, 1, 4]], [0, -1, 0], planting);
        receiver.InstanceOriginXY = (1, insertionDepth);
        if (rpcReceiver) receiver.TypeId = type.Id;
        if (hasSavedOutline)
        {
            receiver.BoundingBox = [0, -2, 1, 4, 2, 5];
            receiver.BoundingBoxIsHeaderOutline = true;
        }

        var caster = QuadWall(602, [[3, -1, 4], [5, -1, 4], [3, -1, 6]], [0, -1, 0], planting);
        caster.TypeId = type.Id;
        caster.InstanceOriginXY = (3, -1);
        caster.Geometry!.Faces.Add(QuadWall(0, [[8, -1, 1], [9, 1, 1], [8, -1, 2]], [2, -1, 0])
            .Geometry!.Faces[0]);

        var document = Document(view, WallWithFace(603), receiver, caster, type);
        document.RawData.ViewGroundShadows = new Dictionary<int, (double, double, int, int)>
        {
            [view.Id] = (3 * Math.PI / 4, Math.Atan(Math.Sqrt(0.5)), 1, 60),
        };

        var content = ElevationPrinter.Collect(document, "south", planeView: view)!;

        if (expectsShadow)
        {
            var shadow = Assert.Single(content.CastShadows!);
            Assert.Same(content.SiteSilhouettes![0], shadow.Key);
            Assert.Equal(2 * FeetToMillimetres * FeetToMillimetres,
                PlanPrinter.SignedArea(Assert.Single(shadow.Value.Rings)), 6);
        }
        else
            Assert.Null(content.CastShadows);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(-0.5, false)]
    public void Collect_CastsOnlyOwnShadowOnRetainedRpcProxy(double extentDepth, bool retained)
    {
        const int planting = (int)BuiltInCategory.OST_Planting;
        var view = new Element
        {
            Id = 900, ViewOrigin = [0, 0, 0], ViewDirection = [0, 1, 0],
            ViewHorizontalDirection = [1, 0, 0], ViewVerticalDirection = [0, 0, 1],
        };
        var type = new Element { Id = 903, CategoryId = planting, NativeIsSymbol = true };
        Add(type, BuiltInParameter.RENDER_RPC_FILENAME, StorageType.String, "RPC tree");
        var tree = QuadWall(601, [[2, -1, 1], [4, -1, 1], [4, -1, 2]], [0, -1, 0], planting);
        tree.TypeId = type.Id;
        tree.InstanceOriginXY = (2.5, -1);
        tree.BoundingBox = [2, -3, 1, 5, extentDepth, 3];
        tree.BoundingBoxIsHeaderOutline = true;
        tree.Geometry!.Faces.Add(QuadWall(0, [[3, -2, 2], [5, -2, 2], [5, -2, 3]], [0, -1, 0])
            .Geometry!.Faces[0]);
        var neighbor = QuadWall(603, [[4, -3, 3], [6, -3, 3], [6, -3, 4]], [0, -1, 0], planting);
        neighbor.TypeId = type.Id;
        neighbor.InstanceOriginXY = (4.5, -3);
        var document = Document(view, WallWithFace(602), tree, neighbor, type);
        document.RawData.ViewGroundShadows = new Dictionary<int, (double, double, int, int)>
        {
            [view.Id] = (3 * Math.PI / 4, Math.Atan(Math.Sqrt(0.5)), 1, 60),
        };

        var content = ElevationPrinter.Collect(document, "south", planeView: view)!;

        if (!retained)
        {
            Assert.Null(content.CastShadows);
            return;
        }
        Assert.NotNull(content.CastShadows);
        var shadow = Assert.Single(content.CastShadows);
        Assert.Same(content.SiteSilhouettes![0], shadow.Key);
        Assert.Equal(FeetToMillimetres * FeetToMillimetres,
            PlanPrinter.SignedArea(Assert.Single(shadow.Value.Rings)), 6);
    }

    [Theory]
    [InlineData(BuiltInCategory.OST_IOSModelGroups)]
    [InlineData(BuiltInCategory.OST_Furniture)]
    public void Collect_ProjectsGroupTemplateGeometryWithItsInstance(BuiltInCategory category)
    {
        // The reference draws the group template copy as well as the placed instance: skipping templates costs
        // 0.6% raster recall on the sample's stair sheet, so both rings project.
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        view.ViewCrop = new(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -2, -1, 5, 5, true);
        var placed = QuadWall(601, [[8, 0, 0], [8, 2, 0], [8, 2, 2], [8, 0, 2]], [1, 0, 0], (int)category);
        var template = QuadWall(602, [[8, 3, 0], [8, 5, 0], [8, 5, 2], [8, 3, 2]], [1, 0, 0], (int)category);
        template.IsGroupTemplate = true;
        var document = Document(view, placed, template);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        Assert.Equal(2, content.Faces.Count);
        Assert.Equal(8, content.Edges.Count(edge => edge.CategoryId == (int)category));
    }

    [Theory]
    [InlineData(3, true, false, 4)]
    [InlineData(3, true, true, 0)]
    [InlineData(3, false, false, 0)]
    [InlineData(2, true, false, 0)]
    public void Collect_KeepsVisibleSmallEquipmentFacesInFineOverviewSections(
        int detailLevel, bool closed, bool covered, int edgeCount)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, detailLevel);
        view.ViewCrop = new(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -2, -1, 2, 5, true);
        var geometry = ZoneBox(1, 1.1, 0, 0.1);
        foreach (var point in geometry.Faces.SelectMany(face => face.OuterVertices!))
            point[0] = 8 + (point[0] - 8) / 8;
        geometry.BrepSolids = [new() { IsClosed = closed, FaceIndices = [0, 1, 2, 3, 4, 5] }];
        int category = (int)BuiltInCategory.OST_SpecialityEquipment;
        var button = new Element { Id = 901, CategoryId = category, Geometry = geometry };
        double wallStart = covered ? -1 : 0.5;
        var wall = QuadWall(902, [[9, wallStart, 0], [9, 1, 0], [9, 1, 3], [9, wallStart, 3]], [1, 0, 0]);
        var document = Document(view, button, wall);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        document.RawData.OpaqueViewsWithSurfacePatterns = new HashSet<int> { view.Id };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        Assert.Equal(edgeCount, content.Edges.Count(edge => edge.CategoryId == category && !edge.IsCut));
    }

    [Theory]
    [InlineData("south")]
    [InlineData("section")]
    public void Collect_KeepsSlopingGroupedEquipmentEdgesThroughStoredGlass(string direction)
    {
        var view = new Element
        {
            Id = 900, ViewOrigin = [0, 0, 0], ViewDirection = [0, 1, 0],
            ViewHorizontalDirection = [1, 0, 0], ViewVerticalDirection = [0, 0, 1],
        };
        int equipment = (int)BuiltInCategory.OST_ElectricalEquipment;
        var cell = QuadWall(600, [[1, 2, 1], [3, 2, 1], [3, 4, 1.5], [1, 4, 1.5]], [0, -0.25, 1], equipment);
        cell.SerializedOwnElementClassId = 1794; // FamilyInstance
        cell.SerializedGroupId = 601;
        cell.Geometry!.Faces[0].PlaneSurface = true;
        var glass = QuadWall(601, [[0, 1, 0.85], [4, 1, 0.85], [4, 5, 1.85], [0, 5, 1.85]],
            [0, -0.25, 1], (int)BuiltInCategory.OST_IOSModelGroups);
        glass.Geometry!.Faces[0].PlaneSurface = true;
        glass.Geometry.Faces[0].NestedRenderStyleId = 602;
        glass.Geometry.Faces.Add(new GeoFace
        {
            OuterVertices = [[0, 1, 0.85], [4, 1, 0.85], [4, 5, 1.85], [0, 5, 1.85]],
            InnerVertices = [[[0.5, 1.25, 0.9125], [3.5, 1.25, 0.9125], [3.5, 4.75, 1.7875], [0.5, 4.75, 1.7875]]],
            Normal = [0, -0.25, 1], PlaneSurface = true,
        });
        var material = new Element { Id = 602, CategoryId = (int)BuiltInCategory.OST_Materials };

        Assert.DoesNotContain(ElevationPrinter.Collect(Document(view, cell, glass, material), direction, planeView: view)!.Edges,
            edge => edge.CategoryId == equipment);
        material.SerializedMaterialTransparency = 0.5;

        var content = ElevationPrinter.Collect(Document(view, cell, glass, material), direction, planeView: view)!;
        Assert.Single(content.Faces, face => face.Outline);
        Assert.Equal(4, content.Edges.Count(edge => edge.CategoryId == equipment));
    }

    [Fact]
    public void DrawContent_UsesAuthoredEquipmentShadingColoursThroughTransparentCovers()
    {
        var view = new Element
        {
            Id = 900, ViewOrigin = [0, 0, 0], ViewDirection = [0, 1, 0],
            ViewHorizontalDirection = [1, 0, 0], ViewVerticalDirection = [0, 0, 1],
        };
        var panel = QuadWall(600, [[0, 2, 0], [4, 2, 0], [4, 2, 3], [0, 2, 3]],
            [0, -1, 0], (int)BuiltInCategory.OST_ElectricalEquipment);
        panel.SerializedOwnElementClassId = 1794; // FamilyInstance
        panel.SerializedGroupId = 620;
        panel.Geometry!.Faces[0].PlaneSurface = true;
        panel.Geometry.Faces[0].NestedRenderStyleId = 610;
        panel.Geometry.Faces.Add(new GeoFace
        {
            OuterVertices = [[0, 1, 0], [4, 1, 0], [4, 1, 3], [0, 1, 3]],
            Normal = [0, -1, 0], PlaneSurface = true, NestedRenderStyleId = 611,
        });
        panel.Geometry.Faces.Add(new GeoFace
        {
            OuterVertices = [[4, 1, 0], [5, 1, 0], [5, 1, 3], [4, 1, 3]],
            Normal = [0, -1, 0], PlaneSurface = true, NestedRenderStyleId = 612,
        });
        var cell = new Element { Id = 610, HasShadingAppearance = true, SerializedMaterialUsesRenderAppearance = false };
        Add(cell, BuiltInParameter.MATERIAL_PARAM_COLOR, StorageType.Integer, 0x333333);
        var glass = new Element { Id = 611, HasShadingAppearance = true, SerializedMaterialTransparency = 0.5 };
        var frame = new Element { Id = 612, HasShadingAppearance = true, SerializedMaterialUsesRenderAppearance = true };
        Add(frame, BuiltInParameter.MATERIAL_PARAM_COLOR, StorageType.Integer, 0);
        var content = ElevationPrinter.Collect(Document(view, panel, cell, glass, frame), "south", planeView: view)!;

        Assert.Equal(2, content.FaceFills!.Count);
        Assert.Contains(content.FaceFills.Values, gray => gray.HasValue && Math.Abs(gray.Value - 0.2) < 1e-9);
        Assert.Contains(content.FaceFills.Values, gray => !gray.HasValue);
        var page = new PdfDocument().AddPage(PdfPageSize.A4);
        ElevationPrinter.DrawContent(page, content, 100, 10, 10);
        Assert.Contains("0.2 0.2 0.2 rg", page.Content);
    }


    [Theory]
    [InlineData(0.5, 6)]
    [InlineData(1.5, 8)]
    public void Collect_OutlinesPlacedSiteMeshWithoutItsDiagonalOrCoveredEdges(double coverDepth, double length)
    {
        var view = new Element
        {
            Id = 900, ViewOrigin = [0, 0, 0], ViewDirection = [0, 1, 0],
            ViewHorizontalDirection = [1, 0, 0], ViewVerticalDirection = [0, 0, 1],
        };
        var mesh = QuadWall(600, [[0, 1, 0], [2, 1, 0], [2, 1, 2]],
            [0, -1, 0], (int)BuiltInCategory.OST_Site);
        mesh.SerializedOwnElementClassId = 1794;
        mesh.Geometry!.Faces.Add(new GeoFace
        {
            OuterVertices = [[0, 1, 0], [2, 1, 2], [0, 1, 2]],
            Normal = [0, -1, 0],
        });
        var cover = QuadWall(601, [[1, coverDepth, 1], [3, coverDepth, 1], [3, coverDepth, 3], [1, coverDepth, 3]],
            [0, -1, 0], (int)BuiltInCategory.OST_Planting);
        var back = QuadWall(602, [[5, 3, 0], [6, 3, 0], [6, 3, 2], [5, 3, 2]], [0, -1, 0]);
        var content = ElevationPrinter.Collect(Document(view, mesh, cover, back), "south", planeView: view)!;
        Assert.Equal(3, content.SiteSilhouettes!.Count);
        Assert.Equal(4, content.SiteOutlines!.Count);
        Assert.Equal(length * FeetToMillimetres, content.SiteOutlines.Sum(edge =>
            Math.Abs(edge.X2 - edge.X1) + Math.Abs(edge.Y2 - edge.Y1)), 6);
        Assert.All(content.SiteOutlines, edge => Assert.True(edge.X1 == edge.X2 || edge.Y1 == edge.Y2));
    }

    [Theory]
    [InlineData(1.5, 2, 0.75)]
    [InlineData(2.5, 1, 2)]
    public void Collect_ClipsTheCreaseBetweenPlanarFacesOfAClosedSiteSolid(double coverDepth, int spans, double length)
    {
        var view = new Element
        {
            Id = 900, ViewOrigin = [0, 0, 0], ViewDirection = [0, 1, 0],
            ViewHorizontalDirection = [1, 0, 0], ViewVerticalDirection = [0, 0, 1],
        };
        double normal = 1 / Math.Sqrt(2);
        var mesh = QuadWall(600, [[0, 3, 0], [1, 2, 0], [1, 2, 2]], [-normal, -normal, 0],
            (int)BuiltInCategory.OST_Site);
        mesh.SerializedOwnElementClassId = 1794;
        var faces = mesh.Geometry!.Faces;
        faces[0].PlaneSurface = true;
        faces[0].MeshMarker = 1;
        faces.Add(new GeoFace
        {
            OuterVertices = [[0, 3, 0], [1, 2, 2], [0, 3, 2]],
            Normal = [-normal, -normal, 0], PlaneSurface = true, MeshMarker = 1,
        });
        faces.Add(new GeoFace
        {
            OuterVertices = [[1, 2, 0], [2, 3, 0], [2, 3, 2], [1, 2, 2]],
            Normal = [normal, -normal, 0], PlaneSurface = true, MeshMarker = 2,
        });
        faces.Add(new GeoFace
        {
            OuterVertices = [[2, 3, 0], [0, 3, 0], [0, 3, 2], [2, 3, 2]],
            Normal = [0, 1, 0], PlaneSurface = true, MeshMarker = 3,
        });
        faces.Add(new GeoFace
        {
            OuterVertices = [[0, 3, 2], [1, 2, 2], [2, 3, 2]],
            Normal = [0, 0, 1], PlaneSurface = true, MeshMarker = 4,
        });
        faces.Add(new GeoFace
        {
            OuterVertices = [[2, 3, 0], [1, 2, 0], [0, 3, 0]],
            Normal = [0, 0, -1], PlaneSurface = true, MeshMarker = 5,
        });
        faces.Add(new GeoFace
        {
            OuterVertices = [[0.5, coverDepth, 0.75], [1.5, coverDepth, 0.75],
                [1.5, coverDepth, 1.25], [0.5, coverDepth, 1.25]],
            Normal = [0, -1, 0], PlaneSurface = true,
        });
        mesh.Geometry.BrepSolids = [new() { IsClosed = true, FaceIndices = [0, 1, 2, 3, 4, 5] }];

        var outlines = ElevationPrinter.Collect(Document(view, mesh), "south", planeView: view)!.SiteOutlines!;
        var crease = outlines.Where(edge => Math.Abs(edge.X1 - FeetToMillimetres) < 1e-6
            && Math.Abs(edge.X2 - FeetToMillimetres) < 1e-6).ToArray();
        Assert.Equal(spans, crease.Length);
        Assert.All(crease, edge => Assert.Equal(length * FeetToMillimetres, Math.Abs(edge.Y2 - edge.Y1), 6));
        Assert.All(outlines, edge => Assert.True(edge.X1 == edge.X2 || edge.Y1 == edge.Y2));
    }

    [Theory]
    [InlineData(60, true, true)]
    [InlineData(0, true, false)]
    [InlineData(60, false, false)]
    public void Collect_UsesTheWholeSiteSolidToCastItsOwnElevationShadow(int intensity, bool closed, bool shades)
    {
        var view = new Element
        {
            Id = 900, ViewOrigin = [0, 0, 0], ViewDirection = [0, 1, 0],
            ViewHorizontalDirection = [1, 0, 0], ViewVerticalDirection = [0, 0, 1],
        };
        var receiver = ZoneBox(0, 2, 3, 4);
        var caster = ZoneBox(0, 2, 1, 1.5);
        foreach (var face in caster.Faces)
        {
            face.PlaneSurface = false;
            foreach (var point in face.OuterVertices!) point[0] = 11 + (point[0] - 8) / 4;
        }
        receiver.Faces.AddRange(caster.Faces);
        receiver.BrepSolids =
        [
            new() { IsClosed = closed, FaceIndices = [0, 1, 2, 3, 4, 5] },
            new() { IsClosed = closed, FaceIndices = [6, 7, 8, 9, 10, 11] },
        ];
        var solid = new Element
        {
            Id = 600, CategoryId = (int)BuiltInCategory.OST_Site, SerializedOwnElementClassId = 1794,
            Geometry = receiver,
        };
        var document = Document(view, solid);
        document.RawData.ViewGroundShadows = new Dictionary<int, (double, double, int, int)>
            { [view.Id] = (3 * Math.PI / 4, 0, 1, intensity) };

        var content = Assert.IsType<ElevationPrinter.ElevationContent>(
            ElevationPrinter.Collect(document, "south", planeView: view));
        Assert.Equal(shades, content.SiteSolidShadows?.SelectMany(shadow => shadow.Rings)
            .Any(ring => PlanPrinter.PointInPolygon(10 * FeetToMillimetres, 0.8 * FeetToMillimetres, ring)) == true);
        if (shades)
            Assert.All(content.SiteSolidShadows!, shadow => Assert.Equal(0.4, shadow.Light, 8));
    }

    [Theory]
    [InlineData("section", 6, 6, true)]
    [InlineData("section", 8, 8, false)]
    [InlineData("east", 6, 6, true)]
    [InlineData("east", 8, 8, false)]
    [InlineData("east", 8, 6, false)]
    public void Collect_ProjectsClosedSiteSolidOutlinesInFrontOfFartherFaces(
        string direction, double wallX, double wallEndX, bool visible)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        var geometry = ZoneBox(0, 2, 0, 2);
        foreach (var face in geometry.Faces)
            foreach (var point in face.OuterVertices!)
                point[0] = 7 + (point[0] - 10) / 10;
        geometry.BrepSolids = [new() { IsClosed = true, FaceIndices = [0, 1, 2, 3, 4, 5] }];
        var solid = new Element
        {
            Id = 600, CategoryId = (int)BuiltInCategory.OST_Site,
            SerializedOwnElementClassId = 1794, Geometry = geometry,
        };
        double slope = (wallX - wallEndX) / 2.25;
        double normalLength = Math.Sqrt(1 + slope * slope);
        var wall = QuadWall(601, [[wallX, 0.75, 0.5], [wallEndX, 3, 0.5],
            [wallEndX, 3, 1.5], [wallX, 0.75, 1.5]], [1 / normalLength, slope / normalLength, 0]);
        var document = Document(view, solid, wall);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };

        var content = ElevationPrinter.Collect(document, direction, planeView: view)!;
        var edges = content.SiteOutlines;
        if (direction == "section")
        {
            var projection = Assert.IsType<ElevationPrinter.SectionSiteProjection>(content.SectionSite);
            Assert.Equal(visible, projection.Rings.Any(ring => PlanPrinter.PointInPolygon(
                1.5 * FeetToMillimetres, FeetToMillimetres, ring)));
            edges = projection.Edges;
        }
        var right = Assert.IsAssignableFrom<IReadOnlyList<ElevationPrinter.CollectedEdge>>(edges)
            .Where(edge => Math.Abs(edge.X1 - 2 * FeetToMillimetres) < 1e-6
            && Math.Abs(edge.X2 - edge.X1) < 1e-6);
        Assert.Equal(visible ? 2 : 1, right.Sum(edge => Math.Abs(edge.Y2 - edge.Y1)) / FeetToMillimetres, 6);
    }

    [Fact]
    public void SiteCreases_KeepsTheSharedCreaseAlongAPlanarFaceOpening()
    {
        var panel = new GeoFace
        {
            PlaneSurface = true, MeshMarker = 1, Normal = [0, -1, 0],
            OuterVertices = [[0, 2, 0], [4, 2, 0], [4, 2, 4], [0, 2, 4]],
            InnerVertices = [[[1, 2, 1], [1, 2, 3], [3, 2, 3], [3, 2, 1]]],
        };
        var reveal = new GeoFace
        {
            PlaneSurface = true, MeshMarker = 2, Normal = [1, 0, 0],
            OuterVertices = [[1, 2, 1], [1, 3, 1], [1, 3, 3], [1, 2, 3]],
        };
        var site = new ElevationPrinter.ElevationShadows.SiteCreases([1, 0, 0], [0, 0, 1], [0, 1, 0], [0, 0, 0], null);
        foreach (var face in new[] { panel, reveal })
        {
            var world = face.OuterVertices!.Select(point => point.Select(value => value * FeetToMillimetres).ToArray()).ToList();
            var ring = world.Select(point => (point[0], point[2])).ToList();
            site.AddFacet(face, world, world, ring, PlanPrinter.SignedArea(ring));
        }

        var edge = Assert.Single(site.Project([], new GeometryData()));
        Assert.Equal(FeetToMillimetres, edge.X1, 6);
        Assert.Equal(FeetToMillimetres, edge.X2, 6);
        Assert.Equal(2 * FeetToMillimetres, Math.Abs(edge.Y2 - edge.Y1), 6);
    }

    [Theory]
    [InlineData(false, true, false, true)]
    [InlineData(false, false, false, false)]
    [InlineData(false, true, true, false)]
    [InlineData(true, true, false, true)]
    [InlineData(true, false, false, false)]
    [InlineData(true, true, true, false)]
    public void SiteCreases_ProjectsThePlacedCircularTrimOfAnIntactSolid(
        bool cylindrical, bool ring, bool clipped, bool visible)
    {
        var arc = new Arc
        {
            Center = [0, 2, 2], Radius = 1, Normal = ring ? [0, 1, 0] : [1, 0, 0],
            Ref = ring ? [1, 0, 0] : [0, 1, 0], Start = 0, End = Math.PI,
        };
        var coedge = new MeshCoedge
        {
            EdgeMarker = 12, Curve = new MeshCurve { Kind = CurveKind.Arc, Lo = 0, Hi = Math.PI, Arc = arc },
        };
        var face = new BrFace
        {
            Marker = 1, SurfaceKind = cylindrical ? SurfaceKind.Cylinder : SurfaceKind.Revolved,
            Cylinder = cylindrical ? new CylinderSurface
            {
                Radius = 1, Origin = [0, 2, 2], Axis = [0, 1, 0], Ref = [1, 0, 0],
                UScale = 1, AngleLo = 0, AngleHi = Math.PI, HeightLo = 0, HeightHi = 1,
            } : null,
            Revolved = cylindrical ? null : new RevolvedSurface { Origin = [0, 2, 2], Axis = [0, 1, 0],
                V0 = 0, U0 = 0, GeEnvelope = [0, 1, 0, Math.PI] },
            Loops = [new Loop { Coedges = [coedge] }],
        };
        var other = new BrFace
        {
            Marker = 2, SurfaceKind = SurfaceKind.Plane, Loops = [new Loop { Coedges = [coedge] }],
        };
        var geometry = new GeometryData
        {
            PlacedSymbolClipped = clipped,
            MeshNodes = [new GeometryNode(1, 0, [face, other], 3, [1, 0, 0, 0, 1, 0, 0, 0, 1, 10, 0, 0])],
        };
        var site = new ElevationPrinter.ElevationShadows.SiteCreases([1, 0, 0], [0, 0, 1], [0, 1, 0], [0, 0, 0], null);

        var strokes = site.Project([], geometry).ToArray();
        if (!visible)
        {
            Assert.Empty(strokes);
            return;
        }

        Assert.Equal(9 * FeetToMillimetres, strokes.Min(edge => Math.Min(edge.X1, edge.X2)), 6);
        Assert.Equal(11 * FeetToMillimetres, strokes.Max(edge => Math.Max(edge.X1, edge.X2)), 6);
        Assert.Equal(2 * FeetToMillimetres, strokes.Max(edge => Math.Max(edge.Y1, edge.Y2)), 6);
        Assert.Contains(strokes, edge => edge.Y1 < 1.01 * FeetToMillimetres);
    }

    [Fact]
    public void Collect_OutlinesPlacedSiteObjectsBehindAnOpaqueDetail()
    {
        var view = SectionView(630, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        var mast = QuadWall(631, [[8, 0, 0], [8, 2, 0], [8, 2, 4], [8, 0, 4]], [1, 0, 0],
            (int)BuiltInCategory.OST_Site);
        mast.SerializedOwnElementClassId = 1794;
        var wall = QuadWall(632, [[9, -1, -1], [9, 3, -1], [9, 3, 2], [9, -1, 2]], [1, 0, 0]);
        var document = Document(view, mast, wall);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };

        var content = ElevationPrinter.Collect(document, "section", planeView: view,
            isDetail: true, cropWindow: (-400, -400, 1000, 1300), viewportScale: 20)!;

        Assert.Single(content.SiteSilhouettes!);
        Assert.Equal(3, content.SiteOutlines!.Count);
        Assert.Equal(2 * FeetToMillimetres, content.SiteOutlines.Min(edge => Math.Min(edge.Y1, edge.Y2)), 6);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Collect_ProjectsAnIntactSiteCylinderThroughTheSectionOpening(bool ambientShadows, bool nativeCylinder)
    {
        var view = SectionView(630, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        var lower = Enumerable.Range(0, 8).Select(i => new[]
        {
            4 + Math.Cos((i + 0.5) * Math.PI / 4), Math.Sin((i + 0.5) * Math.PI / 4), 0d,
        }).ToList();
        var upper = lower.Select(point => new[] { point[0], point[1], 4d }).ToList();
        var geometry = new GeometryData();
        geometry.Faces.Add(new() { Normal = [0, 0, -1], OuterVertices = lower, PlaneSurface = true });
        geometry.Faces.Add(new() { Normal = [0, 0, 1], OuterVertices = upper, PlaneSurface = true });
        for (int i = 0; i < lower.Count; i++)
        {
            int j = (i + 1) % lower.Count;
            double angle = (i + 1) * Math.PI / 4;
            geometry.Faces.Add(new()
            {
                Normal = [Math.Cos(angle), Math.Sin(angle), 0],
                OuterVertices = [lower[i], lower[j], upper[j], upper[i]],
            });
        }
        geometry.BrepSolids = [new() { IsClosed = true, FaceIndices = Enumerable.Range(0, geometry.Faces.Count).ToList() }];
        if (nativeCylinder)
        {
            const int nodeId = 69;
            foreach (var face in geometry.Faces) face.GeometryNode = nodeId;
            geometry.MeshNodes =
            [
                new(nodeId, 0,
                [
                    new() { Marker = 1, SurfaceKind = SurfaceKind.Plane, Loops = [] },
                    new() { Marker = 2, SurfaceKind = SurfaceKind.Cylinder, Cylinder = HalfCylinder(0), Loops = [] },
                    new() { Marker = 3, SurfaceKind = SurfaceKind.Cylinder, Cylinder = HalfCylinder(Math.PI), Loops = [] },
                    new() { Marker = 4, SurfaceKind = SurfaceKind.Plane, Loops = [] },
                ], 1, [1, 0, 0, 0, 1, 0, 0, 0, 1, 4, 0, 0]),
            ];
        }
        var mast = new Element
        {
            Id = 631, CategoryId = (int)BuiltInCategory.OST_Site, SerializedOwnElementClassId = 1794, Geometry = geometry,
        };
        var wall = QuadWall(632, [[7, 0, -10], [7, 10, -10], [7, 10, 14], [7, 0, 14]], [1, 0, 0]);
        Assert.Single(wall.Geometry!.Faces).PlaneSurface = true;
        var document = Document(view, mast, wall);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        if (ambientShadows) document.RawData.ViewAmbientFractions = new Dictionary<int, double> { [view.Id] = 0.5 };

        var content = ElevationPrinter.Collect(document, "section", planeView: view,
            isDetail: true, cropWindow: (-400, -100, 400, 1300), viewportScale: 20)!;

        double halfWidth = FeetToMillimetres * (nativeCylinder ? 1 : Math.Cos(Math.PI / 8));
        Assert.Equal(-halfWidth, content.SiteSilhouettes!.SelectMany(ring => ring).Min(point => point.X), 7);
        Assert.Equal(halfWidth, content.SiteSilhouettes!.SelectMany(ring => ring).Max(point => point.X), 7);
        Assert.Contains(content.SiteOutlines!, edge => Math.Abs(edge.X1 + halfWidth) < 1e-6
            && Math.Abs(edge.X2 + halfWidth) < 1e-6);
        if (!ambientShadows)
        {
            Assert.Null(content.AmbientSiteCylinders);
            return;
        }
        var ring = Assert.Single(content.AmbientSiteCylinders!);
        var image = content.AmbientTones![ring].Image;
        int row = image.Height / 2 * image.Width * 3;
        byte lit = image.Rgb[row];
        byte shaded = image.Rgb[row + 3 * (image.Width - 1)];
        Assert.True(lit - shaded > 20);
        Assert.InRange(image.Rgb[row + 3 * (image.Width / 2)], (byte)(shaded + 1), (byte)(lit - 1));

        static CylinderSurface HalfCylinder(double angle) => new()
        {
            Radius = 1, Origin = [0, 0, 0], Axis = [0, 0, 1], Ref = [1, 0, 0], UScale = 1,
            AngleLo = angle, AngleHi = angle + Math.PI, HeightLo = 0, HeightHi = 4, Outer = true,
        };
    }

    [Theory]
    [InlineData(-0.5, false, 3)]
    [InlineData(0.5, false, 0)]
    [InlineData(2.0, false, 3)]
    [InlineData(0.5, true, 2)]
    public void Collect_PreservesOnlyTheUncoveredEdgesOfAPlacedPolygonMesh(
        double coverDepth, bool opening, int edgeCount)
    {
        var view = new Element
        {
            Id = 900, ViewOrigin = [0, 0, 0], ViewDirection = [0, 1, 0],
            ViewHorizontalDirection = [1, 0, 0], ViewVerticalDirection = [0, 0, 1],
        };
        var mesh = QuadWall(600, [[0, 1, 0], [2, 1, 0], [1, 1, 2]],
            [0, -1, 0], (int)BuiltInCategory.OST_Entourage);
        mesh.SerializedOwnElementClassId = 1794;
        mesh.Geometry!.Faces[0].PolygonMesh = true;
        var cover = QuadWall(601, [[-1, coverDepth, -1], [3, coverDepth, -1], [3, coverDepth, 3], [-1, coverDepth, 3]],
            [0, -1, 0]);
        cover.Geometry!.Faces[0].PlaneSurface = true;
        if (opening)
            cover.Geometry.Faces[0].InnerVertices =
                [[[0.1, coverDepth, 0.5], [0.1, coverDepth, 1.5], [1.9, coverDepth, 1.5], [1.9, coverDepth, 0.5]]];
        var content = Assert.IsType<ElevationPrinter.ElevationContent>(
            ElevationPrinter.Collect(Document(view, mesh, cover), "south", planeView: view));
        if (coverDepth < 0)
        {
            Assert.Empty(content.Faces);
            Assert.Equal(2 * FeetToMillimetres, content.MaxX - content.MinX, 6);
        }
        Assert.Equal(edgeCount, content.SiteOutlines!.Count);
        if (opening)
            Assert.All(content.SiteOutlines, edge =>
            {
                Assert.Equal(0.5 * FeetToMillimetres, Math.Min(edge.Y1, edge.Y2), 6);
                Assert.Equal(1.5 * FeetToMillimetres, Math.Max(edge.Y1, edge.Y2), 6);
            });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Collect_OutlinesBackFacingEntourageWithoutTheMeshDiagonal(bool mixedFacing)
    {
        var view = new Element
        {
            Id = 900, ViewOrigin = [0, 0, 0], ViewDirection = [0, 1, 0],
            ViewHorizontalDirection = [1, 0, 0], ViewVerticalDirection = [0, 0, 1],
        };
        var mesh = QuadWall(600, [[0, 1, 0], [2, 1, 2], [2, 1, 0]], [0, 1, 0],
            (int)BuiltInCategory.OST_Entourage);
        mesh.SerializedOwnElementClassId = 1794;
        mesh.Geometry!.Faces[0].PolygonMesh = true;
        mesh.Geometry.Faces.Add(new GeoFace
        {
            OuterVertices = [[0, 1, 0], [0, 1, 2], [2, 1, 2]],
            Normal = [0, 1, 0], PolygonMesh = true,
        });
        if (mixedFacing)
            mesh.Geometry.Faces.Add(new GeoFace
            {
                OuterVertices = [[0, 0.8, 0], [1, 0.8, 0], [0, 0.8, 1]],
                Normal = [0, -1, 0], PolygonMesh = true,
            });
        var boundary = ElevationPrinter.Collect(Document(view, mesh), "south", planeView: view)!.SiteOutlines!;

        Assert.Equal(mixedFacing ? 7 : 4, boundary.Count);
        Assert.Equal(2 * FeetToMillimetres, boundary.Where(edge => edge.Y1 == 0 && edge.Y2 == 0)
            .Sum(edge => Math.Abs(edge.X2 - edge.X1)), 6);
        Assert.Equal(mixedFacing ? 1 : 0, boundary.Count(edge => edge.X1 != edge.X2 && edge.Y1 != edge.Y2));
    }

    [Theory]
    [InlineData(2, 0.5)]
    [InlineData(4, 2)]
    public void Collect_PaintsEntourageMeshShadowsInFrontOfFartherFaces(double wallDepth, double shadedArea)
    {
        var view = new Element
        {
            Id = 900, ViewOrigin = [0, 0, 0], ViewDirection = [0, 1, 0],
            ViewHorizontalDirection = [1, 0, 0], ViewVerticalDirection = [0, 0, 1],
        };
        var mesh = QuadWall(600, [[0, 3, 0], [2, 3, 0], [0, 3, 2]], [0, -1, 0],
            (int)BuiltInCategory.OST_Entourage);
        mesh.SerializedOwnElementClassId = 1794;
        mesh.Geometry!.Faces[0].PolygonMesh = true;
        mesh.Geometry.Faces.Add(new GeoFace
        {
            OuterVertices = [[2, 1, 0], [4, 1, 0], [2, 1, 2]], Normal = [0, -1, 0], PolygonMesh = true,
        });
        var wall = QuadWall(601, [[0, wallDepth, 0], [1, wallDepth, 0], [1, wallDepth, 2], [0, wallDepth, 2]],
            [0, -1, 0]);
        var document = Document(view, mesh, wall);
        document.RawData.ViewGroundShadows = new Dictionary<int, (double, double, int, int)>
        {
            [view.Id] = (3 * Math.PI / 4, 0, 0, 60),
        };

        var content = ElevationPrinter.Collect(document, "south", planeView: view)!;

        var site = Assert.IsType<ElevationPrinter.VisibleSiteFacets>(content.ForegroundSite);
        Assert.Equal(2, site.Sources.Count);
        Assert.Equal(0.4, site.Light);
        Assert.Equal(shadedArea, site.Shade.Sum(PlanPrinter.SignedArea) / (FeetToMillimetres * FeetToMillimetres), 6);
    }

    [Theory]
    [InlineData("south", 100, false)]
    [InlineData("south", 100, true)]
    [InlineData("section", 50, false)]
    public void Collect_OutlinesOnlyCrossedEntourageBillboards(string direction, int scale, bool extraPlane)
    {
        var view = new Element
        {
            Id = 900, ViewOrigin = [0, 0, 0], ViewDirection = [0, 1, 0],
            ViewHorizontalDirection = [1, 0, 0], ViewVerticalDirection = [0, 0, 1],
        };
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, scale);
        view.ViewCrop = new ViewCropFrame(0, 0, 0, [1, 0, 0], [0, 0, 1], [0, 1, 0], -1, -1, 5, 4, true);
        var mesh = QuadWall(600, [[0, 2, 0], [2, 2, 0], [2, 2, 2]], [0, -1, 0],
            (int)BuiltInCategory.OST_Entourage);
        mesh.SerializedOwnElementClassId = 1794;
        var faces = mesh.Geometry!.Faces;
        faces[0].PolygonMesh = true;
        faces.Add(new GeoFace
        {
            OuterVertices = [[0, 2, 0], [2, 2, 2], [0, 2, 2]], Normal = [0, -1, 0], PolygonMesh = true,
        });
        faces.Add(new GeoFace
        {
            OuterVertices = [[1, 1, 0], [1, 3, 0], [1, 2, 2]], Normal = [1, 0, 0], PolygonMesh = true,
        });
        faces.Add(new GeoFace
        {
            OuterVertices = [[0, 2, 0], [1, 1, 0], [2, 2, 0]], Normal = [0, 0, 1], PolygonMesh = true,
        });
        if (extraPlane)
            faces.Add(new GeoFace
            {
                OuterVertices = [[3, 3, 0], [4, 3, 0], [3, 3, 1]], Normal = [0, -1, 0], PolygonMesh = true,
            });

        var document = Document(view, mesh);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        var content = ElevationPrinter.Collect(document, direction, planeView: view);
        Assert.NotNull(content);
        Assert.Equal(direction == "section", content.WhiteSiteSilhouettes);
        var edges = content.SiteOutlines;
        Assert.NotNull(edges);
        double end = 2 * FeetToMillimetres;
        bool hasDiagonal = edges.Any(edge =>
            edge.X1 == 0 && edge.Y1 == 0 && edge.X2 == end && edge.Y2 == end
            || edge.X2 == 0 && edge.Y2 == 0 && edge.X1 == end && edge.Y1 == end);
        Assert.Equal(extraPlane, hasDiagonal);
        if (!extraPlane)
            Assert.Equal(4, edges.Count(edge => edge.X1 != FeetToMillimetres || edge.X2 != FeetToMillimetres));
    }

    [Theory]
    [InlineData("south", 1, 0.5)]
    [InlineData("south", 3, 2)]
    [InlineData("section", 1, 0.5)]
    [InlineData("section", 3, 2)]
    public void Collect_ProjectsTheVisiblePartOfAnEdgeOnEntouragePanel(string direction, double sideDepth,
        double visibleBottom)
    {
        var view = new Element
        {
            Id = 900, ViewOrigin = [0, 0, 0], ViewDirection = [0, 1, 0],
            ViewHorizontalDirection = [1, 0, 0], ViewVerticalDirection = [0, 0, 1],
        };
        int category = (int)BuiltInCategory.OST_Entourage;
        var figure = QuadWall(600, [[0, 2, 0], [2, 2, 0], [2, 2, 2]], [0, -1, 0], category);
        figure.SerializedOwnElementClassId = 1794;
        var faces = figure.Geometry!.Faces;
        faces[0].PolygonMesh = true;
        faces.AddRange([
            new() { OuterVertices = [[0, 2, 0], [2, 2, 2], [0, 2, 2]], Normal = [0, -1, 0], PolygonMesh = true },
            new() { OuterVertices = [[1, sideDepth, 0.5], [1, sideDepth + 0.5, 0.5], [1, sideDepth + 0.5, 3]],
                Normal = [1, 0, 0], PolygonMesh = true },
            new() { OuterVertices = [[1, sideDepth, 0.5], [1, sideDepth + 0.5, 3], [1, sideDepth, 3]],
                Normal = [1, 0, 0], PolygonMesh = true },
        ]);

        var wall = QuadWall(601, [[8, 2, 0], [10, 2, 0], [10, 2, 4], [8, 2, 4]], [0, -1, 0]);
        var document = Document(view, figure, wall);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        var content = Assert.IsType<ElevationPrinter.ElevationContent>(
            ElevationPrinter.Collect(document, direction, planeView: view));

        var edge = Assert.Single(content.SiteOutlines!, edge => edge.CategoryId == category
            && edge.X1 == FeetToMillimetres && edge.X2 == edge.X1);
        Assert.Equal(visibleBottom * FeetToMillimetres, Math.Min(edge.Y1, edge.Y2), 6);
        Assert.Equal(3 * FeetToMillimetres, Math.Max(edge.Y1, edge.Y2), 6);
    }

    [Theory]
    [InlineData("south")]
    [InlineData("section")]
    public void Collect_KeepsTheNearEdgeOfAnObliqueCrossedBillboard(string direction)
    {
        var view = new Element
        {
            Id = 900, ViewOrigin = [0, 0, 0], ViewDirection = [0, 1, 0],
            ViewHorizontalDirection = [1, 0, 0], ViewVerticalDirection = [0, 0, 1],
        };
        var figure = QuadWall(600, [[0, 2, 0], [4, 4, 0], [4, 4, 2]], [-0.5, 1, 0],
            (int)BuiltInCategory.OST_Entourage);
        figure.SerializedOwnElementClassId = 1794;
        var faces = figure.Geometry!.Faces;
        faces[0].PolygonMesh = true;
        faces.AddRange([
            new() { OuterVertices = [[0, 2, 0], [4, 4, 2], [0, 2, 2]], Normal = [-0.5, 1, 0], PolygonMesh = true },
            new() { OuterVertices = [[1, 5, 0], [3, 1, 0], [3, 1, 2]], Normal = [2, 1, 0], PolygonMesh = true },
            new() { OuterVertices = [[1, 5, 0], [3, 1, 2], [1, 5, 2]], Normal = [2, 1, 0], PolygonMesh = true },
        ]);

        var wall = QuadWall(601, [[8, 2, 0], [10, 2, 0], [10, 2, 4], [8, 2, 4]], [0, -1, 0]);
        var document = Document(view, figure, wall);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        var content = Assert.IsType<ElevationPrinter.ElevationContent>(
            ElevationPrinter.Collect(document, direction, planeView: view));
        var edges = content.SiteOutlines!;
        double exposedX = 3 * FeetToMillimetres;
        var nearEdge = Assert.Single(edges, edge => edge.X1 == exposedX && edge.X2 == exposedX);
        Assert.Equal(0, Math.Min(nearEdge.Y1, nearEdge.Y2), 6);
        Assert.Equal(2 * FeetToMillimetres, Math.Max(nearEdge.Y1, nearEdge.Y2), 6);
        Assert.DoesNotContain(edges, edge => edge.X1 == FeetToMillimetres && edge.X2 == edge.X1);
    }

    [Theory]
    [InlineData("section", -1)]
    [InlineData("south", 1)]
    public void Collect_ProjectsEntourageMeshWithItsOwnHiddenLinesRemoved(string direction, double nearDepth)
    {
        var view = new Element
        {
            Id = 900, ViewOrigin = [0, 0, 0], ViewDirection = [0, 1, 0],
            ViewHorizontalDirection = [1, 0, 0], ViewVerticalDirection = [0, 0, 1],
        };
        var mesh = QuadWall(600, [[0, nearDepth, 0], [4, nearDepth, 0], [0, nearDepth, 4]], [0, -1, 0],
            (int)BuiltInCategory.OST_Entourage);
        mesh.SerializedOwnElementClassId = 1794;
        mesh.Geometry!.Faces[0].PolygonMesh = true;
        mesh.Geometry.Faces.Add(new GeoFace
        {
            OuterVertices = [[0.5, nearDepth + 2, 0.5], [1, nearDepth + 2, 0.5], [0.5, nearDepth + 2.5, 1]],
            Normal = [0, -Math.Sqrt(0.5), Math.Sqrt(0.5)], PolygonMesh = true,
        });

        var wall = QuadWall(601, [[8, 2, 0], [10, 2, 0], [10, 2, 4], [8, 2, 4]], [0, -1, 0]);
        var content = Assert.IsType<ElevationPrinter.ElevationContent>(
            ElevationPrinter.Collect(Document(view, mesh, wall), direction, planeView: view));

        var edges = Assert.IsType<List<ElevationPrinter.CollectedEdge>>(content.SiteOutlines);
        Assert.Equal(3, edges.Count);
        Assert.Equal(4 * FeetToMillimetres, edges.Max(edge => Math.Max(edge.X1, edge.X2)), 6);
        Assert.All(edges, edge => Assert.True(edge.X1 == 0 || edge.X2 == 0));
    }

    [Theory]
    [InlineData(2, true, true)]
    [InlineData(2, false, false)]
    [InlineData(3.1, true, false)]
    public void Collect_ProjectsAnIntersectedCrossedBillboardWholeInAnOpaqueSection(
        double planeY, bool opaque, bool projected)
    {
        var view = new Element
        {
            Id = 900, ViewOrigin = [0, planeY, 0], ViewDirection = [0, 1, 0],
            ViewHorizontalDirection = [1, 0, 0], ViewVerticalDirection = [0, 0, 1],
        };
        var figure = QuadWall(600, [[-2, 0, 0], [1, 3, 0], [1, 3, 2]], [1, -1, 0],
            (int)BuiltInCategory.OST_Entourage);
        figure.SerializedOwnElementClassId = 1794;
        var facets = figure.Geometry!.Faces;
        facets[0].PolygonMesh = true;
        facets.AddRange([
            new() { OuterVertices = [[-2, 0, 0], [1, 3, 2], [-2, 0, 2]], Normal = [1, -1, 0], PolygonMesh = true },
            new() { OuterVertices = [[-1, 3, 0], [1, 1, 0], [1, 1, 2.5]], Normal = [-1, -1, 0], PolygonMesh = true },
            new() { OuterVertices = [[-1, 3, 0], [1, 1, 2.5], [-1, 3, 2.5]], Normal = [-1, -1, 0], PolygonMesh = true },
        ]);
        var rail = QuadWall(601, [[-3, 4, 1], [3, 4, 1], [3, 4, 1.2], [-3, 4, 1.2]],
            [0, -1, 0], (int)BuiltInCategory.OST_StairsRailing);
        var document = Document(view, figure, rail);
        if (opaque) document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        if (!projected)
        {
            Assert.Null(content.SectionBillboards);
            Assert.Contains(content.Edges, edge => edge.Y1 == FeetToMillimetres && edge.Y2 == edge.Y1
                && Math.Abs(edge.X2 - edge.X1) > 5 * FeetToMillimetres);
            return;
        }
        Assert.Equal(-2 * FeetToMillimetres, content.SectionBillboards!.SelectMany(ring => ring).Min(p => p.X), 6);
        Assert.Contains(content.SiteOutlines!, edge => edge.X1 == -2 * FeetToMillimetres && edge.X2 == edge.X1);
        Assert.Contains(content.SiteOutlines!, edge => edge.Y1 == 2 * FeetToMillimetres && edge.Y2 == edge.Y1
            && Math.Min(edge.X1, edge.X2) < -FeetToMillimetres && Math.Abs(Math.Max(edge.X1, edge.X2)) < 1e-6);
        var visibleRail = content.Edges.Where(edge => edge.Y1 == FeetToMillimetres && edge.Y2 == edge.Y1)
            .Select(edge => (Left: Math.Round(Math.Min(edge.X1, edge.X2) / FeetToMillimetres, 6),
                Right: Math.Round(Math.Max(edge.X1, edge.X2) / FeetToMillimetres, 6))).OrderBy(edge => edge.Left).ToArray();
        Assert.Equal(new[] { (-3d, -2d), (1d, 3d) }, visibleRail);
    }

    [Fact]
    public void BillboardFills_OverlaysAmbientToneOnlyWhereTheModelFaceIsBehindThePanel()
    {
        var fills = new ElevationPrinter.ElevationShadows.ProjectedFills([1, 0, 0], [0, 0, 1], [0, 1, 0]);
        List<(double X, double Y)> ring = [(0, 0), (2000, 0), (2000, 2000), (0, 2000)];
        fills.AddPanel(ring, new GeoFace { Normal = [0, -1, 0] },
            [[0, 2000, 0], [2000, 2000, 0], [2000, 2000, 2000], [0, 2000, 2000]]);
        fills.AddCover(ring, [1, -1, 0], [0, 1000, 0], 2000, null);
        var tone = new ElevationPrinter.AmbientPatch(new PdfRasterImage(1, 1, [230, 230, 230]), 0, 0, 2000, 2000);
        var tones = new Dictionary<List<(double X, double Y)>, ElevationPrinter.AmbientPatch>
        {
            [ring] = tone,
        };

        Assert.Null(fills.Project(null));
        var overlay = Assert.Single(fills.Project(tones)!);
        Assert.Same(tone, overlay.Tone);
        Assert.InRange(overlay.Rings.Sum(polygon => Math.Abs(PlanPrinter.SignedArea(polygon))), 1_999_000, 2_000_000);
        Assert.InRange(overlay.Rings.SelectMany(polygon => polygon).Min(point => point.X), 1000, 1001);
    }

    [Theory]
    [InlineData(8, true)]
    [InlineData(0, false)]
    public void Collect_LightsCrossedPlantPanelsInDepthOrder(int hour, bool shaded)
    {
        var view = new Element
        {
            Id = 900, ViewOrigin = [0, 0, 0], ViewDirection = [0, 1, 0],
            ViewHorizontalDirection = [1, 0, 0], ViewVerticalDirection = [0, 0, 1],
            ViewCrop = new ViewCropFrame(0, 0, 0, [1, 0, 0], [0, 0, 1], [0, 1, 0],
                -10, -5, 10, 10, true),
        };
        var tree = QuadWall(600, [[-4, 2, 0], [4, 8, 0], [0, 5, 4]], [0.6, -0.8, 0],
            (int)BuiltInCategory.OST_Planting);
        tree.Geometry!.Faces[0].PolygonMesh = true;
        tree.Geometry.Faces.Add(new GeoFace
        {
            OuterVertices = [[-3, 9, 0], [3, 1, 0], [0, 5, 4]],
            Normal = [0.8, 0.6, 0],
            PolygonMesh = true,
        });
        var wall = QuadWall(601, [[-4, 10, 0], [4, 10, 0], [4, 10, 4], [-4, 10, 4]], [0, -1, 0]);
        var document = Document(view, tree, wall);
        var raw = document.RawData;
        raw.OpaquePlanViews = new HashSet<int> { view.Id };
        raw.OpaqueViewsWithSurfacePatterns = raw.OpaquePlanViews;
        raw.ViewAmbientFractions = new Dictionary<int, double> { [view.Id] = 0.5 };
        uint time = (uint)(2024 << 20 | 3 << 16 | 20 << 11 | hour << 6);
        raw.ViewStillSunDates = new Dictionary<int, uint> { [view.Id] = time };
        raw.SharedTransformIsActiveLocation = true;
        raw.SharedTransform = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0];
        raw.SiteLatitudeRadians = 0;
        raw.SiteLongitudeRadians = 0;
        raw.SiteTimeZoneHours = 0;

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        Assert.Equal(2, content.SiteSilhouettes!.Count);
        Assert.Null(content.CastShadows);
        if (!shaded)
        {
            Assert.Null(content.PlantTones);
            return;
        }

        var tones = content.PlantTones!.OrderBy(pair => pair.Key).ToArray();
        Assert.Equal(2, tones.Length);
        const double squareFoot = FeetToMillimetres * FeetToMillimetres;
        Assert.Equal(10, tones[0].Value.Sum(PlanPrinter.SignedArea) / squareFoot, 3);
        Assert.Equal(6, tones[1].Value.Sum(PlanPrinter.SignedArea) / squareFoot, 3);
        Assert.All(tones[1].Value.SelectMany(ring => ring), point => Assert.True(point.X >= -0.1));
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public void Collect_ProjectsShadowsFromPlacedRailingMeshFacets(bool placed, bool mesh, bool castsShadow)
    {
        var view = new Element
        {
            Id = 900, ViewOrigin = [0, 0, 0], ViewDirection = [0, 1, 0],
            ViewHorizontalDirection = [1, 0, 0], ViewVerticalDirection = [0, 0, 1],
        };
        var wall = QuadWall(600, [[-2, 2, -1], [3, 2, -1], [3, 2, 4], [-2, 2, 4]], [0, -1, 0]);
        Assert.Single(wall.Geometry!.Faces).PlaneSurface = true;
        var railing = QuadWall(601, [[1, 1, 1], [2, 1, 1], [2, 1, 1.01], [1, 1, 1.01]], [0, -1, 0],
            (int)BuiltInCategory.OST_StairsRailing);
        if (!placed) railing.SerializedUnplacedOwnerId = 700;
        var facet = Assert.Single(railing.Geometry!.Faces);
        facet.PlaneSurface = false;
        if (mesh) facet.MeshMarker = 1;
        var document = Document(view, wall, railing);
        document.RawData.ViewGroundShadows = new Dictionary<int, (double, double, int, int)>
        {
            [view.Id] = (3 * Math.PI / 4, Math.Atan(Math.Sqrt(0.5)), 1, 60),
        };

        var content = ElevationPrinter.Collect(document, "south", planeView: view)!;
        if (!castsShadow)
        {
            Assert.Null(content.CastShadows);
            return;
        }

        var (receiver, shadow) = Assert.Single(content.CastShadows!);
        Assert.Contains(content.Faces, face => ReferenceEquals(face.Points, receiver));
        var ring = Assert.Single(shadow.Rings);
        Assert.Equal(0, ring.Min(point => point.X), 6);
        Assert.Equal(FeetToMillimetres, ring.Max(point => point.X), 6);
        Assert.Equal(0, ring.Min(point => point.Y), 6);
        Assert.Equal(0.01 * FeetToMillimetres, ring.Max(point => point.Y), 6);
    }

    [Theory]
    [InlineData(true, 0, true)]
    [InlineData(true, 0.8, false)]
    [InlineData(false, 0, false)]
    [InlineData(true, 0, true, BuiltInCategory.OST_CurtainWallMullions, true)]
    [InlineData(true, 0.8, false, BuiltInCategory.OST_CurtainWallMullions, true)]
    [InlineData(false, 0, false, BuiltInCategory.OST_CurtainWallMullions, true)]
    [InlineData(true, 0, false, BuiltInCategory.OST_CurtainWallMullions, false)]
    [InlineData(true, 0, false, BuiltInCategory.OST_CurtainWallMullions, true, true)]
    [InlineData(true, 0, true, BuiltInCategory.OST_Doors, true, false, true)]
    [InlineData(true, 0.9, false, BuiltInCategory.OST_Doors, true, false, true)]
    [InlineData(true, 0, false, BuiltInCategory.OST_Doors, true)]
    public void Collect_ProjectsShadowsFromPlacedOpaqueElevationCasters(
        bool placed, double transparency, bool castsShadow,
        BuiltInCategory category = BuiltInCategory.OST_StructuralColumns, bool patterned = false,
        bool shallowRecess = false, bool curtainHosted = false)
    {
        var view = new Element
        {
            Id = 900, ViewOrigin = [0, 0, 0], ViewDirection = [0, 1, 0],
            ViewHorizontalDirection = [1, 0, 0], ViewVerticalDirection = [0, 0, 1],
        };
        var wall = QuadWall(600, [[-3, 2, 0], [3, 2, 0], [3, 2, 6], [-3, 2, 6]], [0, -1, 0]);
        Assert.Single(wall.Geometry!.Faces).PlaneSurface = true;
        double near = shallowRecess ? 1.985 : 0.5;
        double far = shallowRecess ? 1.995 : 1.5;
        var element = QuadWall(601, [[0, near, 2], [0, far, 2], [0, far, 5], [0, near, 5]], [1, 0, 0],
            (int)category);
        if (!placed) element.SerializedUnplacedOwnerId = 700;
        if (curtainHosted) element.SerializedCurtainHostId = wall.Id;
        var material = new Element { Id = 602, SerializedMaterialTransparency = transparency };
        var caster = Assert.Single(element.Geometry!.Faces);
        caster.PlaneSurface = true;
        caster.RenderStyleId = material.Id;
        var document = Document(view, wall, element, material);
        if (patterned) document.RawData.OpaqueViewsWithSurfacePatterns = new HashSet<int> { view.Id };
        document.RawData.ViewGroundShadows = new Dictionary<int, (double, double, int, int)>
        {
            [view.Id] = (3 * Math.PI / 4, Math.Atan(Math.Sqrt(0.5)), 1, 60),
        };

        var content = ElevationPrinter.Collect(document, "south", planeView: view)!;
        if (!castsShadow)
        {
            Assert.Null(content.CastShadows);
            return;
        }

        var (receiver, shadow) = Assert.Single(content.CastShadows!);
        Assert.Same(Assert.Single(content.Faces).Points, receiver);
        Assert.Equal(0.4, shadow.Light, 6);
        var ring = Assert.Single(shadow.Rings);
        Assert.Equal(-1.5 * FeetToMillimetres, ring.Min(point => point.X), 6);
        Assert.Equal(-0.5 * FeetToMillimetres, ring.Max(point => point.X), 6);
    }

    [Theory]
    [InlineData(0.5, true)]
    [InlineData(-2, false)]
    [InlineData(0.5, true, true)]
    [InlineData(0.5, false, true, true)]
    [InlineData(0.5, false, true, false, false)]
    [InlineData(-2, true, true)]
    public void Collect_ProjectsShadowsOntoObliqueModelFaces(
        double slope, bool receivesShadow, bool foundationFacet = false, bool warped = false, bool verifiedCaster = true)
    {
        var view = new Element
        {
            Id = 900, ViewOrigin = [0, 0, 0], ViewDirection = [0, 1, 0],
            ViewHorizontalDirection = [1, 0, 0], ViewVerticalDirection = [0, 0, 1],
        };
        const double left = -2, right = 1;
        double normalLength = Math.Sqrt(1 + slope * slope);
        var surface = QuadWall(600,
            [[left, 3 + slope * left, 0], [right, 3 + slope * right, 0],
                [right, 3 + slope * right, 6], [left, 3 + slope * left + (warped ? 0.1 : 0), 6]],
            [slope / normalLength, -1 / normalLength, 0],
            (int)(foundationFacet ? BuiltInCategory.OST_StructuralFoundation : BuiltInCategory.OST_Walls));
        var face = Assert.Single(surface.Geometry!.Faces);
        face.PlaneSurface = !foundationFacet;
        if (foundationFacet) face.MeshMarker = 1;
        double castX = slope < 0 ? 3 : 0;
        var column = QuadWall(601, [[castX, 0.5, 2], [castX, 1.5, 2], [castX, 1.5, 5], [castX, 0.5, 5]], [1, 0, 0],
            (int)BuiltInCategory.OST_StructuralColumns);
        var material = new Element
        {
            Id = 602, HasShadingAppearance = true, SerializedMaterialUsesRenderAppearance = !verifiedCaster,
            SerializedMaterialTransparency = 0,
        };
        var caster = Assert.Single(column.Geometry!.Faces);
        caster.PlaneSurface = true;
        caster.RenderStyleId = material.Id;
        var document = Document(view, surface, column, material);
        document.RawData.ViewGroundShadows = new Dictionary<int, (double, double, int, int)>
        {
            [view.Id] = (3 * Math.PI / 4, Math.Atan(Math.Sqrt(0.5)), 1, 60),
        };

        var content = ElevationPrinter.Collect(document, "south", planeView: view)!;
        if (!receivesShadow)
        {
            Assert.Null(content.CastShadows);
            return;
        }

        var (receiver, shadow) = Assert.Single(content.CastShadows!);
        Assert.Same(Assert.Single(content.Faces).Points, receiver);
        var ring = Assert.Single(shadow.Rings);
        Assert.Equal((slope < 0 ? -1.5 : -5.0 / 3) * FeetToMillimetres, ring.Min(point => point.X), 6);
        Assert.Equal((slope < 0 ? -0.5 : -1) * FeetToMillimetres, ring.Max(point => point.X), 6);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Collect_PaintsAFaceTurnedAwayBehindTheFacesOfItsOwnSolid(bool transparent)
    {
        var view = new Element
        {
            Id = 900, ViewOrigin = [0, 0, 0], ViewDirection = [0, 1, 0],
            ViewHorizontalDirection = [1, 0, 0], ViewVerticalDirection = [0, 0, 1],
        };
        // A column at 45 degrees: the face towards the view stands at depth 2.5 and the far face at 4. The inclined
        // face turned away carries four corners at depth 1 and one at 5 (an outline with many vertices at one end),
        // so the average of its corners (1.8) lies
        // nearer than the face towards the view, although the solid's back can never be in front of its front.
        var faces = new[]
        {
            (Corners: new double[][] { [0, 2.5, 0], [1, 2.5, 0], [1, 2.5, 3], [0, 2.5, 3] }, Normal: new double[] { 0, -1, 0 }),
            (Corners: new double[][] { [-1, 1, 0], [-0.5, 1, 0], [0, 1, 0], [1, 1, 0], [0, 5, 4] },
                Normal: new[] { 0, Math.Sqrt(0.5), -Math.Sqrt(0.5) }),
            (Corners: new double[][] { [2, 4, 0], [3, 4, 0], [3, 4, 3], [2, 4, 3] }, Normal: new double[] { 0, 1, 0 }),
        };
        var column = new Element
        {
            Id = 601, CategoryId = (int)BuiltInCategory.OST_StructuralColumns,
            Geometry = new GeometryData
            {
                Faces = [.. faces.Select(face => QuadWall(0, face.Corners, face.Normal).Geometry!.Faces[0])],
            },
        };
        var material = new Element { Id = 602, SerializedMaterialTransparency = transparent ? 0.5 : 0 };
        foreach (var face in column.Geometry!.Faces) face.PlaneSurface = true;
        column.Geometry.Faces[1].RenderStyleId = material.Id;
        var document = Document(view, column, material);

        var content = ElevationPrinter.Collect(document, "south", planeView: view)!;

        Assert.Equal(3, content.Faces.Count);
        // The face towards the view paints last, over the back of its own solid. A transparent back keeps its depth.
        var last = content.Faces[^1].Points;
        Assert.Equal(transparent ? -1 : 0, last.Min(point => point.X) / FeetToMillimetres, 6);
        Assert.Equal(transparent ? 5 : 4, last.Count);
    }

    [Fact]
    public void PaintOrder_PaintsATurnedFaceUnderTheFacingFaceThatSetItsDepth()
    {
        List<(double X, double Y)> Ring() => [(0, 0), (1, 0), (1, 1)];
        var front = (Ring(), 2.0, true);
        var back = (Ring(), 1.0, false);

        var painted = ElevationPrinter.PaintOrder([front, back], [(1, false), (1, false)], new HashSet<int> { 1 });

        Assert.Equal([back.Item1, front.Item1], painted.Select(face => face.Points), ReferenceEqualityComparer.Instance);
    }

    [Fact]
    public void PaintOrder_KeepsTheFacesTurnedAwayOfEachSolidBehindItsFacingFacesOnly()
    {
        List<(double X, double Y)> Ring() => [(0, 0), (1, 0), (1, 1)];
        var front = (Ring(), 2.0, true);
        var turned = (Ring(), 1.5, false);
        var transparentTurned = (Ring(), 1.5, false);
        var far = (Ring(), 4.0, false);
        var other = (Ring(), 3.0, true);
        var faces = new[] { front, turned, transparentTurned, far, other };
        var owners = new[] { (1, false), (1, false), (1, true), (1, false), (2, false) };

        var painted = ElevationPrinter.PaintOrder(faces, owners, new HashSet<int> { 1, 2, 3 });

        // The turned face of the solid takes the depth of its far face and paints before the other solid in
        // between; the transparent one and the faces towards the view keep theirs.
        Assert.Equal([turned.Item1, far.Item1, other.Item1, front.Item1, transparentTurned.Item1],
            painted.Select(face => face.Points), ReferenceEqualityComparer.Instance);
    }

    [Theory]
    [InlineData(4, "south", false, 4)]
    [InlineData(-4, "south", false, 0)]
    [InlineData(4, "section", true, 4)]
    [InlineData(-4, "section", true, 0)]
    [InlineData(4, "section", false, 0)]
    public void Collect_InksTheEdgesOfAVisibleInclinedWallTop(
        double slope, string direction, bool opaqueSection, int edgeCount)
    {
        var view = new Element
        {
            Id = 900, ViewOrigin = [0, 0, 0], ViewDirection = [0, 1, 0],
            ViewHorizontalDirection = [1, 0, 0], ViewVerticalDirection = [0, 0, 1],
        };
        double normal = 1 / Math.Sqrt(1 + slope * slope);
        var wall = QuadWall(600, [[0, 16, 0], [5, 16, 0], [5, 16 + 3 * slope, 3], [0, 16 + 3 * slope, 3]],
            [0, -normal, slope * normal]);
        Assert.Single(wall.Geometry!.Faces).PlaneSurface = true;

        var document = Document(view, wall);
        if (opaqueSection) document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };

        var content = ElevationPrinter.Collect(document, direction, planeView: view)!;

        Assert.Single(content.Faces);
        Assert.Equal(edgeCount, content.Edges.Count);
        Assert.Equal(edgeCount / 2, content.Edges.Count(edge => Math.Abs(edge.X1 - edge.X2) < 1e-6
            && Math.Abs(Math.Abs(edge.Y2 - edge.Y1) - 3 * FeetToMillimetres) < 1e-6));
    }

    [Fact]
    public void Collect_ProjectsShadowsOntoAnInclinedWallTop()
    {
        var view = new Element
        {
            Id = 900, ViewOrigin = [0, 0, 0], ViewDirection = [0, 1, 0],
            ViewHorizontalDirection = [1, 0, 0], ViewVerticalDirection = [0, 0, 1],
        };
        double normal = Math.Sqrt(0.5);
        var wall = QuadWall(600, [[-2, 2, 1], [3, 2, 1], [3, 5, 4], [-2, 5, 4]], [0, -normal, normal]);
        var caster = QuadWall(601, [[1, 1, 4], [2, 1, 4], [2, 1, 5], [1, 1, 5]], [0, -1, 0]);
        Assert.Single(wall.Geometry!.Faces).PlaneSurface = true;
        Assert.Single(caster.Geometry!.Faces).PlaneSurface = true;
        var document = Document(view, wall, caster);
        document.RawData.ViewGroundShadows = new Dictionary<int, (double, double, int, int)>
        {
            [view.Id] = (3 * Math.PI / 4, Math.Atan(Math.Sqrt(0.5)), 1, 60),
        };

        var content = ElevationPrinter.Collect(document, "south", planeView: view)!;

        Assert.NotNull(content.CastShadows);
        var shadow = Assert.Single(content.CastShadows).Value;
        var ring = Assert.Single(shadow.Rings);
        Assert.Equal(-1.5 * FeetToMillimetres, ring.Min(point => point.X), 6);
        Assert.Equal(0, ring.Max(point => point.X), 6);
        Assert.Equal(2 * FeetToMillimetres, ring.Min(point => point.Y), 6);
        Assert.Equal(2.5 * FeetToMillimetres, ring.Max(point => point.Y), 6);
    }

    [Fact]
    public void Collect_ShadesOnlyTheVisiblePlantFacetsFromInViewCasters()
    {
        var view = new Element
        {
            Id = 900, ViewOrigin = [0, 0, 0], ViewDirection = [0, 1, 0],
            ViewHorizontalDirection = [1, 0, 0], ViewVerticalDirection = [0, 0, 1],
        };
        int planting = (int)BuiltInCategory.OST_Planting;
        var back = QuadWall(600, [[0, 2, 0], [3, 2, 0], [0, 2, 3]], [0, -1, 0], planting);
        var front = QuadWall(601, [[0, 1, 0], [1, 1, 0], [0, 1, 1]], [0, -1, 0], planting);
        var caster = QuadWall(602, [[1.5, 0.5, 1.5], [3.5, 0.5, 1.5], [1.5, 0.5, 3.5]], [0, -1, 0], planting);
        var outside = QuadWall(603, [[4, -1, 4], [5, -1, 4], [4, -1, 5]], [0, -1, 0], planting);
        var document = Document(view, back, front, caster, outside, WallWithFace(604));
        document.RawData.ViewGroundShadows = new Dictionary<int, (double, double, int, int)>
        {
            [view.Id] = (3 * Math.PI / 4, Math.Atan(Math.Sqrt(0.5)), 1, 60),
        };

        var content = ElevationPrinter.Collect(document, "south", planeView: view)!;
        Assert.Equal(3, content.SiteSilhouettes!.Count);
        var (receiver, shadow) = Assert.Single(content.CastShadows!);
        Assert.Same(content.SiteSilhouettes[0], receiver);
        Assert.Equal(1.5 * FeetToMillimetres * FeetToMillimetres,
            shadow.Rings.Sum(PlanPrinter.SignedArea), 5);
    }

    [Theory]
    [InlineData(true, 0, true)]
    [InlineData(true, 0.8, false)]
    [InlineData(false, 0, false)]
    public void Collect_ProjectsOpaqueSkylightShadowsOntoTheirSlopedRoof(bool hosted, double transparency, bool castsShadow)
    {
        var view = new Element
        {
            Id = 900, ViewOrigin = [0, 0, 0], ViewDirection = [0, 1, 0],
            ViewHorizontalDirection = [1, 0, 0], ViewVerticalDirection = [0, 0, 1],
        };
        var roof = QuadWall(600, [[0, 2, 1], [6, 2, 1], [6, 6, 3], [0, 6, 3]],
            [0, -1 / Math.Sqrt(5), 2 / Math.Sqrt(5)], (int)BuiltInCategory.OST_Roofs);
        var slope = Assert.Single(roof.Geometry!.Faces);
        slope.PlaneSurface = true;
        slope.InnerVertices = [[[4, 3, 1.5], [5, 3, 1.5], [5, 4, 2], [4, 4, 2]]];
        var material = new Element { Id = 601, SerializedMaterialTransparency = transparency };
        var skylight = QuadWall(602, [[3, 1, 3], [4, 1, 3], [4, 1, 4], [3, 1, 4]],
            [0, -1, 0], (int)BuiltInCategory.OST_Windows);
        if (hosted) skylight.SerializedHostId = roof.Id;
        var frame = Assert.Single(skylight.Geometry!.Faces);
        frame.PlaneSurface = true;
        frame.RenderStyleId = material.Id;
        var document = Document(view, roof, skylight, material);
        document.RawData.ViewGroundShadows = new Dictionary<int, (double, double, int, int)>
        {
            [view.Id] = (3 * Math.PI / 4, Math.Atan(Math.Sqrt(0.5)), 1, 60),
        };

        var content = ElevationPrinter.Collect(document, "south", planeView: view)!;
        if (!castsShadow)
        {
            Assert.Null(content.CastShadows);
            return;
        }

        var shadow = Assert.Single(content.CastShadows!).Value;
        Assert.Single(shadow.Openings);
        var ring = Assert.Single(shadow.Rings);
        Assert.Equal(2d / 3 * FeetToMillimetres, ring.Min(point => point.X), 6);
        Assert.Equal(7d / 3 * FeetToMillimetres, ring.Max(point => point.X), 6);
        Assert.Equal(4d / 3 * FeetToMillimetres, ring.Min(point => point.Y), 6);
        Assert.Equal(5d / 3 * FeetToMillimetres, ring.Max(point => point.Y), 6);
    }

    [Fact]
    public void Collect_SectionClipsPlacedSiteContextAndOmitsSymbolGeometry()
    {
        var view = SectionView(900, [0, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 50);
        int planting = (int)BuiltInCategory.OST_Planting;
        var placed = QuadWall(600, [[1, 0, 0], [-1, 4, 0], [-1, 4, 4], [1, 0, 4]],
            [2, 1, 0], planting);
        var symbol = QuadWall(601, [[-1, 0, 0], [-1, 4, 0], [-1, 4, 4], [-1, 0, 4]],
            [1, 0, 0], planting);
        symbol.NativeIsSymbol = true;
        var wall = QuadWall(602, [[-2, 0, 0], [-2, 4, 0], [-2, 4, 4], [-2, 0, 4]], [1, 0, 0]);
        var document = Document(view, placed, symbol, wall);

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;
        var context = Assert.Single(content.Context);
        Assert.Equal(2 * FeetToMillimetres, context.Points.Min(p => p.X), 6);
        Assert.Equal(4 * FeetToMillimetres, context.Points.Max(p => p.X), 6);
    }

    [Fact]
    public void Collect_PaintsSmallTerrainFacetOnlyPastTheSectionPlane()
    {
        var view = new Element
        {
            Id = 900, ViewOrigin = [0, 0, 0], ViewDirection = [0, 1, 0],
            ViewHorizontalDirection = [1, 0, 0], ViewVerticalDirection = [0, 0, 1],
            ViewCrop = new ViewCropFrame(0, 0, 0, [1, 0, 0], [0, 0, 1], [0, 1, 0],
                -5, -1, 5, 5, true),
        };
        var wall = QuadWall(601, [[-4, 3, 0], [4, 3, 0], [4, 3, 4], [-4, 3, 4]], [0, -1, 0]);
        int category = (int)BuiltInCategory.OST_Topography;
        var terrain = QuadWall(602, [[0, -1, 0], [2, -1, 0], [0, 1, 2]], [0, -1, 1], category);
        var foreground = QuadWall(603, [[-3, -2, 0], [-1, -2, 0], [-3, -1, 2]], [0, -2, 1], category);
        var document = Document(view, wall, terrain, foreground);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        document.RawData.OpaqueViewsWithSurfacePatterns = document.RawData.OpaquePlanViews;

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;
        var painted = Assert.Single(content.Context);
        Assert.True(painted.Terrain);
        Assert.Equal(FeetToMillimetres, painted.Points.Min(p => p.Y), 6);
        Assert.Equal(2 * FeetToMillimetres, painted.Points.Max(p => p.Y), 6);
        Assert.Equal(0.5 * FeetToMillimetres * FeetToMillimetres,
            Math.Abs(PlanPrinter.SignedArea(painted.Points)), 6);
    }

    [Fact]
    public void Collect_PaintsSmallTerrainFacetOverElevationSkyWithoutCastShadows()
    {
        var view = new Element
        {
            Id = 900, ViewOrigin = [0, 0, 0], ViewDirection = [0, 1, 0],
            ViewHorizontalDirection = [1, 0, 0], ViewVerticalDirection = [0, 0, 1],
            ViewCrop = new ViewCropFrame(0, 0, 0, [1, 0, 0], [0, 0, 1], [0, 1, 0],
                -5, -1, 5, 5, true),
        };
        var wall = QuadWall(601, [[-4, 3, 0], [4, 3, 0], [4, 3, 4], [-4, 3, 4]], [0, -1, 0]);
        int category = (int)BuiltInCategory.OST_Topography;
        var terrain = QuadWall(602, [[0, 1, 1], [2, 1, 1], [0, 2, 2]], [0, -1, 1], category);
        var offscreen = QuadWall(603, [[6, 1, 1], [8, 1, 1], [6, 2, 2]], [0, -1, 1], category);
        var document = Document(view, wall, terrain, offscreen);
        document.RawData.ViewSkyGradients = new Dictionary<int, (int, int, int?)>
        {
            [view.Id] = (0xD0D0D0, 0xF0F0F0, 0xAAAAAA),
        };

        var content = ElevationPrinter.Collect(document, "south", planeView: view)!;

        Assert.NotNull(content.SkyGradient);
        Assert.Null(content.CastShadows);
        var painted = Assert.Single(content.Context);
        Assert.True(painted.Terrain);
        Assert.Equal(0, painted.Points.Min(point => point.X));
        Assert.Equal(2 * FeetToMillimetres, painted.Points.Max(point => point.X), 6);
    }

    [Fact]
    public void Collect_InLitElevationPlantingShowsThroughNearerOpeningAndInFrontOfBackdrop()
    {
        var view = new Element
        {
            Id = 900, ViewOrigin = [0, 0, 0], ViewDirection = [0, 1, 0],
            ViewHorizontalDirection = [1, 0, 0], ViewVerticalDirection = [0, 0, 1],
        };
        var tree = QuadWall(600, [[0, 2, 0], [4, 2, 0], [0, 2, 4]], [0, -1, 0],
            (int)BuiltInCategory.OST_Planting);
        var screen = QuadWall(601, [[0, 1, 0], [2, 1, 0], [2, 1, 2], [0, 1, 2]], [0, -1, 0]);
        var face = screen.Geometry!.Faces[0];
        face.PlaneSurface = true;
        face.InnerVertices = [[[0.5, 1, 0.5], [1.5, 1, 0.5], [1.5, 1, 1.5], [0.5, 1, 1.5]]];
        var backdrop = QuadWall(602, [[0, 5, 0], [4, 5, 0], [4, 5, 4], [0, 5, 4]], [0, -1, 0]);
        var document = Document(view, tree, screen, backdrop);
        document.RawData.ViewGroundShadows = new Dictionary<int, (double, double, int, int)>
        {
            [view.Id] = (3 * Math.PI / 4, Math.Atan(Math.Sqrt(0.5)), 1, 60),
        };

        var content = ElevationPrinter.Collect(document, "south", planeView: view)!;
        var planting = Assert.IsType<ElevationPrinter.VisibleSiteFacets>(content.ForegroundSite);
        Assert.Same(Assert.Single(content.SiteSilhouettes!), Assert.Single(planting.Sources));
        Assert.Equal(5 * FeetToMillimetres * FeetToMillimetres,
            planting.Rings.Sum(PlanPrinter.SignedArea), 5);
    }

    [Fact]
    public void Collect_ProjectsAnOffscreenTreeShadowOntoSlopingTerrain()
    {
        var view = new Element
        {
            Id = 900, ViewOrigin = [0, 0.5, 0], ViewDirection = [0, 1, 0],
            ViewHorizontalDirection = [1, 0, 0], ViewVerticalDirection = [0, 0, 1],
        };
        var terrain = QuadWall(600, [[-1, 1, 0.5], [4, 1, 0.5], [4, 6, 3], [-1, 6, 3]],
            [0, -0.5, 1], (int)BuiltInCategory.OST_Topography);
        terrain.Geometry!.Faces[0].PlaneSurface = true;
        var tree = QuadWall(601, [[2, 0, 2], [3, 0, 2], [3, 0, 3], [2, 0, 3]],
            [0, -1, 0], (int)BuiltInCategory.OST_Planting);
        tree.Geometry!.Faces[0].PlaneSurface = true;
        var backdrop = QuadWall(602, [[-2, 4, -1], [5, 4, -1], [5, 4, 4], [-2, 4, 4]], [0, -1, 0]);
        var document = Document(view, terrain, tree, backdrop);
        document.RawData.ViewGroundShadows = new Dictionary<int, (double, double, int, int)>
        {
            [view.Id] = (3 * Math.PI / 4, Math.Atan(Math.Sqrt(0.5)), 1, 60),
        };

        var content = ElevationPrinter.Collect(document, "south", planeView: view)!;
        Assert.Null(content.SiteSilhouettes);
        var (receiver, shadow) = Assert.Single(content.CastShadows!);
        Assert.Same(Assert.Single(content.Context).Points, receiver);
        var ring = Assert.Single(shadow.Rings);
        Assert.Equal(0, ring.Min(point => point.X), 6);
        Assert.Equal(5.0 / 3 * FeetToMillimetres, ring.Max(point => point.X), 6);
        Assert.Equal(2.0 / 3 * FeetToMillimetres, ring.Min(point => point.Y), 6);
        Assert.Equal(FeetToMillimetres, ring.Max(point => point.Y), 6);
    }

    [Theory]
    [InlineData(true, -0.5, false)]
    [InlineData(true, 0.5, true)]
    [InlineData(false, -0.5, true)]
    public void Collect_UsesTheRpcInsertionDepthForVisibleShadows(bool rpc, double insertionDepth, bool shadesWall)
    {
        const int planting = (int)BuiltInCategory.OST_Planting;
        var view = new Element
        {
            Id = 900, ViewOrigin = [0, 0, 0], ViewDirection = [0, 1, 0],
            ViewHorizontalDirection = [1, 0, 0], ViewVerticalDirection = [0, 0, 1],
        };
        var terrain = QuadWall(600, [[-0.5, 1, 0], [4.5, 1, 0], [4.5, 6, 3], [-0.5, 6, 3]],
            [0, -0.6, 1], (int)BuiltInCategory.OST_Topography);
        var tree = QuadWall(601, [[2, -1, 2], [3, 1, 2], [3, 1, 3], [2, -1, 3]], [2, -1, 0], planting);
        tree.InstanceOriginXY = (2.5, insertionDepth);
        tree.NativeRootClassName = "FamilyInstance";
        var type = new Element { Id = 903, CategoryId = planting, NativeIsSymbol = true };
        if (rpc) Add(type, BuiltInParameter.RENDER_RPC_FILENAME, StorageType.String, "RPC tree");
        tree.TypeId = type.Id;
        var wall = QuadWall(602, [[0, 2, -1], [4, 2, -1], [4, 2, 4], [0, 2, 4]], [0, -1, 0]);
        foreach (var element in new[] { terrain, tree, wall }) element.Geometry!.Faces[0].PlaneSurface = true;
        var document = Document(view, terrain, tree, wall, type);
        document.RawData.ViewGroundShadows = new Dictionary<int, (double, double, int, int)>
        {
            [view.Id] = (3 * Math.PI / 4, Math.Atan(Math.Sqrt(0.5)), 1, 60),
        };

        var content = ElevationPrinter.Collect(document, "south", planeView: view)!;
        var shadows = Assert.IsType<Dictionary<List<(double X, double Y)>, ElevationPrinter.CastShadow>>(content.CastShadows);
        Assert.Equal(shadesWall, shadows.ContainsKey(Assert.Single(content.Faces).Points));
        Assert.True(shadows.ContainsKey(Assert.Single(content.Context).Points));
        Assert.Single(content.SiteSilhouettes!);
    }

    [Theory]
    [InlineData(-12, true, BuiltInCategory.OST_Walls)]
    [InlineData(-0.5, false, BuiltInCategory.OST_Walls)]
    [InlineData(-12, true, BuiltInCategory.OST_Planting)]
    [InlineData(-0.5, false, BuiltInCategory.OST_Planting)]
    [InlineData(-12, true, BuiltInCategory.OST_StairsRailing)]
    [InlineData(-0.5, false, BuiltInCategory.OST_StairsRailing)]
    [InlineData(-12, true, BuiltInCategory.OST_RailingTopRail)]
    public void Collect_ProjectsTheStoredSunOntoTheFrontWallThroughCasterOpenings(double viewDepth, bool casterVisible,
        BuiltInCategory casterCategory)
    {
        var view = new Element
        {
            Id = 900, ViewOrigin = [0, viewDepth, 0], ViewDirection = [0, 1, 0],
            ViewHorizontalDirection = [1, 0, 0], ViewVerticalDirection = [0, 0, 1],
        };
        var receiver = QuadWall(600, [[0, 0, 0], [4, 0, 0], [4, 0, 3], [0, 0, 3]], [0, -1, 0]);
        var caster = QuadWall(601, [[2, -1, 2], [3, -1, 2], [3, -1, 3], [2, -1, 3]], [0, -1, 0],
            (int)casterCategory);
        var behind = QuadWall(602, [[0, 1, 0], [4, 1, 0], [4, 1, 3], [0, 1, 3]], [0, 1, 0]);
        foreach (var wall in new[] { receiver, caster, behind }) wall.Geometry!.Faces[0].PlaneSurface = true;
        caster.Geometry!.Faces[0].InnerVertices =
            [[[2.25, -1, 2.25], [2.75, -1, 2.25], [2.75, -1, 2.75], [2.25, -1, 2.75]]];
        var document = Document(view, receiver, caster, behind);

        Assert.Null(ElevationPrinter.Collect(document, "south", planeView: view)!.CastShadows);
        document.RawData.ViewGroundShadows = new Dictionary<int, (double, double, int, int)>
        {
            [view.Id] = (3 * Math.PI / 4, Math.Atan(Math.Sqrt(0.5)), 1, 60),
        };
        var content = ElevationPrinter.Collect(document, "south", planeView: view)!;
        if (!casterVisible)
        {
            Assert.Equal(2, content.Faces.Count);
            Assert.Null(content.CastShadows);
            return;
        }
        var shadow = Assert.Single(content.CastShadows!).Value;

        Assert.Equal(0.4, shadow.Light, 8);
        Assert.Equal(2, shadow.Rings.Count);
        Assert.Equal(FeetToMillimetres, shadow.Rings[0].Min(p => p.X), 6);
        Assert.Equal(2 * FeetToMillimetres, shadow.Rings[0].Max(p => p.Y), 6);
        Assert.Equal(1.25 * FeetToMillimetres, shadow.Rings[1].Min(p => p.X), 6);
        Assert.True(PlanPrinter.SignedArea(shadow.Rings[0]) > 0);
        Assert.True(PlanPrinter.SignedArea(shadow.Rings[1]) < 0);

        var terrain = new ElevationPrinter.TerrainHatch(0, 0, -100,
            [new(0, 600, 1200, 700, 0, 0, -1, -1, 0, 0, 0, 0)], []);
        var pdf = new PdfDocument();
        var page = pdf.AddPage(PdfPageSize.A1.Landscape);
        ElevationPrinter.DrawContent(page, content with { GroundHatch = terrain }, 100, 10, 10);
        Assert.Equal(2, CountOccurrences(PdfTestContent.Read(pdf), "W* n"));
    }

    [Theory]
    [InlineData(8, 0.0, 1)]
    [InlineData(6, 0.0, 0)]
    [InlineData(8, 0.8, 0)]
    public void Collect_ClipsSlopingRailingSpansBehindOpaqueOverviewWalls(double wallX, double transparency, double start)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -3, -3, 6, 7, true);
        var wall = QuadWall(901, [[wallX, -1, -1], [wallX, 1, -1], [wallX, 1, 3], [wallX, -1, 3]], [1, 0, 0]);
        wall.TypeId = 902;
        var material = new Element { Id = 903, SerializedMaterialTransparency = transparency };
        var wallFace = Assert.Single(wall.Geometry!.Faces);
        wallFace.PlaneSurface = true;
        wallFace.RenderStyleId = material.Id;
        const int railingCategory = (int)BuiltInCategory.OST_StairsRailing;
        var rail = QuadWall(904, [[7, 0, 0], [7, 4, 4], [7, 4, 4.5], [7, 0, 0.5]], [1, 0, 0], railingCategory);
        var document = Document(view, wall, material, rail);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        document.RawData.OpaqueViewsWithSurfacePatterns = new HashSet<int> { view.Id };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        var slopes = content.Edges.Where(edge => edge.CategoryId == railingCategory
            && Math.Abs(edge.X1 - edge.X2) > 1e-6 && Math.Abs(edge.Y1 - edge.Y2) > 1e-6).ToArray();
        Assert.Equal(2, slopes.Length);
        Assert.All(slopes, edge =>
        {
            Assert.Equal(start * FeetToMillimetres, Math.Min(edge.X1, edge.X2), 6);
            Assert.Equal(4 * FeetToMillimetres, Math.Max(edge.X1, edge.X2), 6);
        });
    }

    [Theory]
    [InlineData("south", false)]
    [InlineData("section", false)]
    [InlineData("section", true)]
    public void Collect_OnlyOutlinesTheVisibleSpansOfAPlacedPlant(string direction, bool treeCover)
    {
        const int planting = (int)BuiltInCategory.OST_Planting;
        var view = new Element
        {
            Id = 900, ViewOrigin = [0, 0, 0], ViewDirection = [0, 1, 0],
            ViewHorizontalDirection = [1, 0, 0], ViewVerticalDirection = [0, 0, 1],
        };
        var tree = Mesh(901, [[0, 4, 0], [2, 4, 0], [2, 4, 2], [0, 4, 2]], [0, -1, 0], planting);
        var cover = Mesh(902, [[1.5, 2, 0.5], [3, 2, 0.5], [3, 6, 1.5], [1.5, 6, 1.5]],
            [0, -1, 4], treeCover ? planting : (int)BuiltInCategory.OST_Walls);
        var wall = QuadWall(903, [[4, 4, 0], [5, 4, 0], [5, 4, 2], [4, 4, 2]], [0, -1, 0]);
        var sliced = Mesh(904, [[10, -1, 0], [12, 1, 0], [12, 1, 2], [10, -1, 2]], [1, -1, 0], planting);
        var document = Document(view, tree, cover, wall, sliced);
        document.RawData.OpaqueViewsWithSurfacePatterns = new HashSet<int> { view.Id };

        var content = ElevationPrinter.Collect(document, direction, planeView: view)!;
        var right = content.SiteOutlines!.Where(edge => edge.CategoryId == planting
                && Math.Abs(edge.X1 - 2 * FeetToMillimetres) < 1e-6 && Math.Abs(edge.X1 - edge.X2) < 1e-6)
            .Select(edge => (Start: Math.Min(edge.Y1, edge.Y2), End: Math.Max(edge.Y1, edge.Y2)))
            .OrderBy(span => span.Start).ToArray();

        Assert.Collection(right,
            span =>
            {
                Assert.Equal(0, span.Start, 6);
                Assert.Equal(0.5 * FeetToMillimetres, span.End, 6);
            },
            span =>
            {
                Assert.InRange(span.Start, FeetToMillimetres - 0.01, FeetToMillimetres);
                Assert.Equal(2 * FeetToMillimetres, span.End, 6);
            });
        Assert.DoesNotContain(content.SiteOutlines!, edge => edge.CategoryId == planting
            && Math.Min(edge.X1, edge.X2) == 0 && Math.Max(edge.X1, edge.X2) == 2 * FeetToMillimetres
            && edge.Y1 != edge.Y2);
        var slicedOutline = content.SiteOutlines!.Where(edge =>
            Math.Min(edge.X1, edge.X2) > 9 * FeetToMillimetres).ToArray();
        Assert.Equal(3, slicedOutline.Length);
        Assert.All(slicedOutline, edge => Assert.Equal(12 * FeetToMillimetres, Math.Max(edge.X1, edge.X2), 6));

        static Element Mesh(int id, double[][] vertices, double[] normal, int category)
        {
            var first = QuadWall(id, [vertices[0], vertices[1], vertices[2]], normal, category);
            var last = QuadWall(id, [vertices[0], vertices[2], vertices[3]], normal, category);
            first.Geometry!.Faces.Add(last.Geometry!.Faces[0]);
            foreach (var face in first.Geometry.Faces) face.PolygonMesh = true;
            return first;
        }
    }

    [Theory]
    [InlineData(BuiltInCategory.OST_Ceilings, true, 3, true)]
    [InlineData(BuiltInCategory.OST_Ceilings, false, 3, false)]
    [InlineData(BuiltInCategory.OST_Ceilings, true, 2, true)]
    [InlineData(BuiltInCategory.OST_Ceilings, true, 1, true)]
    [InlineData(BuiltInCategory.OST_Ceilings, false, 1, false)]
    [InlineData(BuiltInCategory.OST_Floors, true, 3, true)]
    [InlineData(BuiltInCategory.OST_Floors, false, 3, false)]
    [InlineData(BuiltInCategory.OST_Floors, true, 2, true)]
    [InlineData(BuiltInCategory.OST_Floors, true, 1, true)]
    [InlineData(BuiltInCategory.OST_Floors, false, 1, false)]
    public void Collect_OpaqueHorizontalCutStopsAtDecodedOpenings(
        BuiltInCategory hostCategory, bool closedOpening, int detailLevel, bool split)
    {
        int category = (int)hostCategory;
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, detailLevel);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -3, -1, 3, 2, true);
        var host = QuadWall(901, [[9, -2, 0], [9, 2, 0], [11, 2, 0], [11, -2, 0]], [0, 0, -1], category);
        host.BoundingBox = [9, -2, 0, 11, 2, 0.25];
        var faces = host.Geometry!.Faces;
        faces[0].InnerVertices = [[[9.5, -0.5, 0], [10.5, -0.5, 0], [10.5, 0.5, 0], [9.5, 0.5, 0]]];
        faces.Add(new()
        {
            Normal = [0, 0, 1],
            OuterVertices = [[9, -2, 0.25], [11, -2, 0.25], [11, 2, 0.25], [9, 2, 0.25]],
            InnerVertices = [[[9.5, -0.5, 0.25], [9.5, 0.5, 0.25], [10.5, 0.5, 0.25], [10.5, -0.5, 0.25]]],
        });
        foreach (double y in new[] { -2d, 2d })
            faces.Add(new()
            {
                Normal = [0, Math.Sign(y), 0],
                OuterVertices = [[9, y, 0], [11, y, 0], [11, y, 0.25], [9, y, 0.25]],
            });
        if (closedOpening)
        {
            foreach (double y in new[] { -0.5, 0.5 })
                faces.Add(new()
                {
                    Normal = [0, -Math.Sign(y), 0],
                    OuterVertices = [[9.5, y, 0], [10.5, y, 0], [10.5, y, 0.25], [9.5, y, 0.25]],
                });
            faces.Add(new()
            {
                Normal = [1, 0, 0],
                OuterVertices = [[9.5, -0.5, 0], [9.5, 0.5, 0], [9.5, 0.5, 0.25], [9.5, -0.5, 0.25]],
            });
        }
        var doc = Document(view, host);
        doc.RawData.OpaquePlanViews = new HashSet<int> { view.Id };

        var content = Assert.IsType<ElevationPrinter.ElevationContent>(
            ElevationPrinter.Collect(doc, "section", planeView: view, viewportScale: 100));

        foreach (double y in new[] { 0d, 0.25 * FeetToMillimetres })
        {
            var lines = content.Edges.Where(edge => edge.CategoryId == category && edge.IsCut
                && Math.Abs(edge.Y1 - y) < 1e-6 && Math.Abs(edge.Y2 - y) < 1e-6).ToArray();
            Assert.Equal(split ? 2 : 1, lines.Length);
            Assert.Equal((split ? 3 : 4) * FeetToMillimetres,
                lines.Sum(edge => Math.Abs(edge.X2 - edge.X1)), 6);
            if (split)
            {
                Assert.DoesNotContain(lines, edge => Math.Min(edge.X1, edge.X2) < 0 && Math.Max(edge.X1, edge.X2) > 0);
                Assert.Contains(content.Edges, edge => edge.CategoryId == category && !edge.IsCut
                    && Math.Abs(edge.Y1 - y) < 1e-6 && Math.Abs(edge.Y2 - y) < 1e-6
                    && Math.Min(edge.X1, edge.X2) < 0 && Math.Max(edge.X1, edge.X2) > 0);
            }
        }
    }

    [Theory]
    [InlineData(3, true, false, null, true, 1)]
    [InlineData(3, true, true, null, true, 1)]
    [InlineData(3, true, true, 10.5, true, 1)]
    [InlineData(3, true, true, 9.9, false, 1)]
    [InlineData(2, true, false, null, false, 1)]
    [InlineData(3, false, false, null, false, 1)]
    [InlineData(3, true, false, null, true, 4)]
    public void Collect_PatternedOverviewSectionDrawsTheClosedFloorLayers(
        int viewDetail, bool patterns, bool opening, double? curvedPatchX, bool expected, int discipline)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, viewDetail);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -3, -1, 3, 2, true);
        const int floorCategory = (int)BuiltInCategory.OST_Floors;
        var floor = QuadWall(901, [[9, -2, 0], [11, -2, 0], [11, -2, 1], [9, -2, 1]], [0, -1, 0], floorCategory);
        floor.BoundingBox = [9, -2, 0, 11, 2, 1];
        floor.TypeId = 902;
        floor.Geometry!.Faces.Add(QuadWall(0, [[11, 2, 0], [9, 2, 0], [9, 2, 1], [11, 2, 1]], [0, 1, 0]).Geometry!.Faces[0]);
        floor.Geometry.Faces.Add(QuadWall(0, [[9, -2, 0], [9, 2, 0], [11, 2, 0], [11, -2, 0]], [0, 0, -1]).Geometry!.Faces[0]);
        floor.Geometry.Faces.Add(QuadWall(0, [[9, -2, 1], [11, -2, 1], [11, 2, 1], [9, 2, 1]], [0, 0, 1]).Geometry!.Faces[0]);
        if (opening)
        {
            floor.Geometry.Faces[2].InnerVertices = [[[9.5, -0.5, 0], [10.5, -0.5, 0], [10.5, 0.5, 0], [9.5, 0.5, 0]]];
            floor.Geometry.Faces[3].InnerVertices = [[[9.5, -0.5, 1], [9.5, 0.5, 1], [10.5, 0.5, 1], [10.5, -0.5, 1]]];
            floor.Geometry.Faces.AddRange([
                new() { Normal = [0, 1, 0], OuterVertices = [[9.5, -0.5, 0], [9.5, -0.5, 1], [10.5, -0.5, 1], [10.5, -0.5, 0]] },
                new() { Normal = [0, -1, 0], OuterVertices = [[9.5, 0.5, 0], [10.5, 0.5, 0], [10.5, 0.5, 1], [9.5, 0.5, 1]] },
                new() { Normal = [1, 0, 0], OuterVertices = [[9.5, -0.5, 0], [9.5, 0.5, 0], [9.5, 0.5, 1], [9.5, -0.5, 1]] },
                new() { Normal = [-1, 0, 0], OuterVertices = [[10.5, -0.5, 0], [10.5, -0.5, 1], [10.5, 0.5, 1], [10.5, 0.5, 0]] },
            ]);
        }
        if (curvedPatchX is double x)
            floor.Geometry.Faces.Add(new()
            {
                CurvedSurface = true, Normal = [0, 1, 0],
                OuterVertices = [[x, 2, 0], [x + 0.25, 2, 0], [x + 0.25, 2, 1], [x, 2, 1]],
            });
        var type = new Element
        {
            Id = 902,
            SerializedHostTypeLayers = [
                new(BitConverter.DoubleToInt64Bits(0.25), 1, -1, 903, -1, 0, 1),
                new(0, 100, -1, 904, -1, 1, 1),
                new(BitConverter.DoubleToInt64Bits(0.75), 1, -1, 905, -1, 2, 1),
            ],
        };
        var document = Document(view, floor, type);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        if (patterns) document.RawData.OpaqueViewsWithSurfacePatterns = new HashSet<int> { view.Id };
        Add(view, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, discipline);
        document.RawData.UnshadedHiddenLineViews = new HashSet<int> { view.Id };
        var top = new TfBlockDeserializer.PatternGrid(0, 0, 0, 0, 0.01, [0.004, 0.01], 0);
        var bottom = top with { Angle = Math.PI / 3, Segments = [] };
        document.RawData.MaterialPatterns = new Dictionary<int, (int, int, int?)> { [903] = (906, -1, 0), [905] = (907, -1, 0) };
        document.RawData.FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
            { [906] = ("Top", [top]), [907] = ("Bottom", [bottom]) };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;
        var fills = content.LayerHatches ?? [];
        if (opening)
        {
            bool cutsAcrossOpening = content.Edges.Any(edge => edge.IsCut && edge.CategoryId == floorCategory
                && Math.Abs(edge.Y1) < 1e-6 && Math.Abs(edge.Y2) < 1e-6
                && Math.Min(edge.X1, edge.X2) < 0 && Math.Max(edge.X1, edge.X2) > 0);
            Assert.Equal(!expected, cutsAcrossOpening);
        }
        const double boundary = 0.75 * FeetToMillimetres;
        bool LayerEdge(ElevationPrinter.CollectedEdge edge) =>
            !edge.IsCut && edge.CategoryId == floorCategory && Math.Abs(edge.Y1 - boundary) < 1e-6
            && Math.Abs(edge.Y2 - boundary) < 1e-6;

        var spans = new List<(double Start, double End)>();
        if (expected)
        {
            if (opening) spans.AddRange([(-2, -0.5), (0.5, 2)]);
            else spans.Add((-2, 2));
        }
        Assert.Equal(spans, content.Edges.Where(LayerEdge).Select(edge => Span(edge.X1, edge.X2)).OrderBy(x => x.Start));
        Assert.Equal(2 * spans.Count, fills.Count);
        Assert.Equal(spans, fills.Where(fill => ReferenceEquals(fill.Grids[0], top))
            .Select(fill => Span(fill.Polygon.Min(p => p.X), fill.Polygon.Max(p => p.X))).OrderBy(x => x.Start));
        if (expected)
        {
            Assert.Same(top, Assert.Single(fills[0].Grids));
            Assert.Equal(boundary, fills[0].Polygon.Min(p => p.Y), 6);
            Assert.Same(bottom, Assert.Single(fills[1].Grids));
            Assert.Equal(boundary, fills[1].Polygon.Max(p => p.Y), 6);
            Assert.All(fills, fill => Assert.Equal(0.1, fill.PenWidth));
            Assert.All(fills, fill => Assert.Equal(
                discipline == 4 ? ElevationPrinter.EngineeringHalftone(0) : (PdfColor?)null, fill.Color));
            var pdf = new PdfDocument();
            ElevationPrinter.DrawContent(pdf.AddPage(PdfPageSize.A1.Landscape), content, 100, 10, 10, 0.82,
                clipRect: (-900, -300, 900, 600));
            Assert.Contains("/Pattern cs", PdfTestContent.Read(pdf));
        }

        static (double Start, double End) Span(double a, double b) =>
            (Math.Round(Math.Min(a, b) / FeetToMillimetres, 9), Math.Round(Math.Max(a, b) / FeetToMillimetres, 9));
    }

    [Theory]
    [InlineData(3, true, 10, true)]
    [InlineData(2, true, 10, false)]
    [InlineData(3, false, 10, false)]
    [InlineData(3, true, 13, false)]
    public void Collect_FineElevationDrawsLayerInterfacesInTheFloorCut(
        int detail, bool patterns, double planeX, bool expected)
    {
        var view = SectionView(900, [planeX, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, detail);
        view.ViewCrop = new ViewCropFrame(planeX, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -3, -1, 3, 2, true);
        const int category = (int)BuiltInCategory.OST_Floors;
        var floor = new Element
        {
            Id = 901, TypeId = 902, CategoryId = category,
            BoundingBox = [8, -2, 0, 12, 2, 1], Geometry = ZoneBox(0, 1, -2, 2),
        };
        var type = new Element
        {
            Id = 902,
            SerializedHostTypeLayers = [
                new(BitConverter.DoubleToInt64Bits(0.25), 1, -1, 903, -1, 0, 1),
                new(0, 100, -1, 904, -1, 1, 1),
                new(BitConverter.DoubleToInt64Bits(0.75), 1, -1, 905, -1, 2, 1),
            ],
        };
        var document = Document(view, floor, type);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        if (patterns) document.RawData.OpaqueViewsWithSurfacePatterns = new HashSet<int> { view.Id };

        var content = ElevationPrinter.Collect(document, "west", planeView: view)!;

        const double layerY = 0.75 * FeetToMillimetres;
        var interfaces = content.Edges.Where(edge => edge.CategoryId == category && !edge.IsCut
            && Math.Abs(edge.Y1 - layerY) < 1e-6 && Math.Abs(edge.Y2 - layerY) < 1e-6);
        if (expected)
        {
            var edge = Assert.Single(interfaces);
            Assert.Equal(-2 * FeetToMillimetres, Math.Min(edge.X1, edge.X2), 6);
            Assert.Equal(2 * FeetToMillimetres, Math.Max(edge.X1, edge.X2), 6);
        }
        else Assert.Empty(interfaces);
    }

    [Theory]
    [InlineData("south", BuiltInCategory.OST_Walls, 1, true, 2, true)]
    [InlineData("south", BuiltInCategory.OST_Walls, 5, true, 0, true)]
    [InlineData("south", BuiltInCategory.OST_Walls, 1, false, 0, true)]
    [InlineData("south", BuiltInCategory.OST_Floors, 1, true, 2, false)]
    [InlineData("south", BuiltInCategory.OST_Floors, 5, true, 0, false)]
    [InlineData("south", BuiltInCategory.OST_Floors, 1, false, 0, false)]
    [InlineData("section", BuiltInCategory.OST_BuildingPad, 1, true, 2, false)]
    [InlineData("section", BuiltInCategory.OST_BuildingPad, 5, true, 0, false)]
    [InlineData("section", BuiltInCategory.OST_BuildingPad, 1, false, 0, false)]
    [InlineData("section", BuiltInCategory.OST_Walls, 1, true, 2, false)]
    [InlineData("section", BuiltInCategory.OST_Walls, 5, true, 0, false)]
    [InlineData("section", BuiltInCategory.OST_Walls, 1, false, 0, false)]
    [InlineData("section", BuiltInCategory.OST_StructuralFoundation, 1, true, 2, false)]
    [InlineData("section", BuiltInCategory.OST_StructuralFoundation, 1, false, 0, false)]
    [InlineData("section", BuiltInCategory.OST_Floors, 1, true, 0, false)]
    public void Collect_CroppedViewClipsSupportedProjectionOnlyBehindPlacedTerrain(string direction,
        BuiltInCategory modelCategory, double terrainDepth, bool placed, double firstVisibleX, bool castsShadows)
    {
        var view = new Element
        {
            Id = 900, ViewOrigin = [0, 0, 0], ViewDirection = [0, 1, 0],
            ViewHorizontalDirection = [1, 0, 0], ViewVerticalDirection = [0, 0, 1],
            ViewCrop = new ViewCropFrame(0, 0, 0, [1, 0, 0], [0, 0, 1], [0, 1, 0], -2, -1, 6, 6, true),
        };
        var model = QuadWall(601, [[0, 4, 1], [4, 4, 1], [4, 4, 5], [0, 4, 5]], [0, -1, 0], (int)modelCategory);
        var terrain = QuadWall(600,
            [[-1, terrainDepth, 0], [2, terrainDepth, 0], [2, terrainDepth + 2, 3], [-1, terrainDepth + 2, 3]],
            [0, -1.5, 1], (int)BuiltInCategory.OST_Topography);
        terrain.Geometry!.Faces[0].PlaneSurface = true;
        if (!placed) terrain.SerializedUnplacedOwnerId = 700;
        var document = Document(view, model, terrain);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        if (direction == "section")
            document.RawData.OpaqueViewsWithSurfacePatterns = new HashSet<int> { view.Id };
        if (castsShadows)
            document.RawData.ViewGroundShadows = new Dictionary<int, (double, double, int, int)>
            {
                [view.Id] = (3 * Math.PI / 4, Math.Atan(Math.Sqrt(0.5)), 1, 60),
            };

        var content = ElevationPrinter.Collect(document, direction, planeView: view)!;

        var bottom = Assert.Single(content.Edges, edge => edge.CategoryId == (int)modelCategory
            && Math.Abs(edge.Y1 - FeetToMillimetres) < 1e-6 && Math.Abs(edge.Y2 - FeetToMillimetres) < 1e-6);
        Assert.Equal(firstVisibleX * FeetToMillimetres, Math.Min(bottom.X1, bottom.X2), 6);
        Assert.Equal(4 * FeetToMillimetres, Math.Max(bottom.X1, bottom.X2), 6);
        bool clipsFace = firstVisibleX > 0;
        if (!clipsFace) Assert.Null(content.TerrainClippedFaces);
        else
        {
            var (face, visible) = Assert.Single(content.TerrainClippedFaces!);
            Assert.Same(Assert.Single(content.Faces).Points, face);
            Assert.Equal(12 * FeetToMillimetres * FeetToMillimetres, visible.Sum(ring => Math.Abs(PlanPrinter.SignedArea(ring))), 6);
        }
    }

    [Theory]
    [InlineData(1, true, true, true)]
    [InlineData(1, true, false, false)]
    [InlineData(1, false, true, false)]
    [InlineData(-4, true, true, false)]
    [InlineData(5, true, true, false)]
    public void Collect_OverviewSectionShadesPatternedWallsFromPlacedTerrain(
        double terrainDepth, bool placed, bool ambientLight, bool shaded)
    {
        var view = new Element
        {
            Id = 900, ViewOrigin = [0, 0, 0], ViewDirection = [0, 1, 0],
            ViewHorizontalDirection = [1, 0, 0], ViewVerticalDirection = [0, 0, 1],
            ViewCrop = new ViewCropFrame(0, 0, 0, [1, 0, 0], [0, 0, 1], [0, 1, 0], -3, -1, 6, 6, true),
        };
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        var wall = QuadWall(901, [[0, 4, 1], [4, 4, 1], [4, 4, 4], [0, 4, 4]], [0, -1, 0]);
        var face = Assert.Single(wall.Geometry!.Faces);
        face.PlaneSurface = true;
        face.RenderStyleId = 903;
        var terrain = QuadWall(902,
            [[-5, terrainDepth, 0], [7, terrainDepth, 0], [7, terrainDepth + 2, 3], [-5, terrainDepth + 2, 3]],
            [0, -1.5, 1], (int)BuiltInCategory.OST_Topography);
        Assert.Single(terrain.Geometry!.Faces).PlaneSurface = true;
        if (!placed) terrain.SerializedUnplacedOwnerId = 905;
        var document = Document(view, wall, terrain);
        var grid = new TfBlockDeserializer.PatternGrid(0, 0, 0, 0, 0.01, [0.001, 0.01], Target: 0, Orientation: 0);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        document.RawData.OpaqueViewsWithSurfacePatterns = new HashSet<int> { view.Id };
        document.RawData.MaterialPatterns = new Dictionary<int, (int, int, int?)> { [903] = (-1, 904, 0) };
        document.RawData.FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
            { [904] = ("Surface", [grid]) };
        if (ambientLight) document.RawData.ViewAmbientLight = new Dictionary<int, double> { [view.Id] = 0.8 };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        var surface = Assert.Single(content.Hatch!.DashedFaces).Key;
        var tone = content.AmbientTones?.GetValueOrDefault(surface);
        Assert.Equal(shaded, tone != null);
    }

    [Theory]
    [InlineData(1, 0, true, true, true)]
    [InlineData(8, 0, true, true, false)]
    [InlineData(1, 0, false, false, false)]
    [InlineData(1, 0.25, true, false, false)]
    public void Collect_OverviewSectionShadesUnpatternedExteriorWallCores(
        double terrainDepth, double transparency, bool ambientLight, bool neutralFill, bool shaded)
    {
        var view = new Element
        {
            Id = 900, ViewOrigin = [0, 0, 0], ViewDirection = [0, 1, 0],
            ViewHorizontalDirection = [1, 0, 0], ViewVerticalDirection = [0, 0, 1],
            ViewCrop = new ViewCropFrame(0, 0, 0, [1, 0, 0], [0, 0, 1], [0, 1, 0], -3, -1, 6, 6, true),
        };
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        var material = new Element { Id = 903, SerializedMaterialTransparency = transparency };
        var type = new Element
        {
            Id = 904, SerializedBasicWallTypeFunction = 1,
            SerializedHostTypeLayers = [new(BitConverter.DoubleToInt64Bits(0.5), 1, 0, material.Id, -1, 0, 0)],
        };
        var wall = QuadWall(901, [[0, 4, 1], [4, 6, 1], [4, 6, 4], [0, 4, 4]], [1 / Math.Sqrt(5), -2 / Math.Sqrt(5), 0]);
        wall.TypeId = type.Id;
        var face = Assert.Single(wall.Geometry!.Faces);
        face.PlaneSurface = true;
        face.RenderStyleId = material.Id;
        var terrain = QuadWall(902,
            [[-5, terrainDepth, 0], [7, terrainDepth, 0], [7, terrainDepth + 2, 3], [-5, terrainDepth + 2, 3]],
            [0, -1.5, 1], (int)BuiltInCategory.OST_Topography);
        Assert.Single(terrain.Geometry!.Faces).PlaneSurface = true;
        var document = Document(view, wall, type, material, terrain);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        document.RawData.OpaqueViewsWithSurfacePatterns = new HashSet<int> { view.Id };
        if (ambientLight) document.RawData.ViewAmbientLight = new Dictionary<int, double> { [view.Id] = 0.8 };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        var points = Assert.Single(content.Faces).Points;
        Assert.Equal(neutralFill ? 253 / 255d : (double?)null, content.FaceFills?.GetValueOrDefault(points));
        var tone = content.AmbientTones?.GetValueOrDefault(points);
        Assert.Equal(shaded, tone != null);
        if (tone != null) Assert.Contains(tone.Image.Rgb, gray => gray < 253);
    }

    [Theory]
    [InlineData(3, 0, false, true)]
    [InlineData(55, 0, false, false)]
    [InlineData(3, 0.5, false, false)]
    [InlineData(3, 0, true, false)]
    public void Collect_OverviewSectionUsesOnlyVisibleOpaqueWallsForScreenShadows(
        double casterDepth, double transparency, bool covered, bool shaded)
    {
        var view = new Element
        {
            Id = 900, ViewOrigin = [0, 0, 0], ViewDirection = [0, 1, 0],
            ViewHorizontalDirection = [1, 0, 0], ViewVerticalDirection = [0, 0, 1],
            ViewCrop = new ViewCropFrame(0, 0, 0, [1, 0, 0], [0, 0, 1], [0, 1, 0], -55, -30, 15, 30, true),
        };
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        var receiver = QuadWall(901, [[2, 50, -4], [10, 50, -4], [10, 50, 4], [2, 50, 4]], [0, -1, 0]);
        Assert.Single(receiver.Geometry!.Faces).PlaneSurface = true;
        receiver.Geometry.Faces[0].RenderStyleId = 903;
        var caster = QuadWall(902, [[-50, casterDepth, -25], [0, casterDepth, -25],
            [0, casterDepth, 25], [-50, casterDepth, 25]], [0, -1, 0]);
        var material = new Element { Id = 905, SerializedMaterialTransparency = transparency };
        Assert.Single(caster.Geometry!.Faces).PlaneSurface = true;
        caster.Geometry.Faces[0].RenderStyleId = material.Id;
        var cover = QuadWall(906, [[-51, 1, -26], [1, 1, -26], [1, 1, 26], [-51, 1, 26]],
            [0, -1, 0], (int)BuiltInCategory.OST_GenericModel);
        Assert.Single(cover.Geometry!.Faces).PlaneSurface = true;
        var document = covered ? Document(view, receiver, caster, material, cover) : Document(view, receiver, caster, material);
        var grid = new TfBlockDeserializer.PatternGrid(0, 0, 0, 0, 0.01, [0.001, 0.01], Target: 0, Orientation: 0);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        document.RawData.OpaqueViewsWithSurfacePatterns = new HashSet<int> { view.Id };
        document.RawData.ViewAmbientLight = new Dictionary<int, double> { [view.Id] = 0.8 };
        document.RawData.MaterialPatterns = new Dictionary<int, (int, int, int?)> { [903] = (-1, 904, 0) };
        document.RawData.FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
            { [904] = ("Surface", [grid]) };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        Assert.Null(content.AmbientTones);
        var surface = Assert.Single(content.Hatch!.DashedFaces).Key;
        var shadow = content.ScreenTones?.GetValueOrDefault(surface);
        Assert.Equal(shaded, shadow != null);
        if (shadow != null) Assert.Contains(shadow.Image.Rgb, value => value < 250);
    }

    [Theory]
    [InlineData(null, true, false, 8.0)]
    [InlineData(null, true, true, 4.02)]
    [InlineData(5.0, true, false, 2.0)]
    [InlineData(null, false, false, 8.0)]
    [InlineData(null, false, true, 4.02)]
    public void Project_KeepsTheVisibleSpansOfPlantingEdges(
        double? farDepth, bool edgeOn, bool terrainCover, double visibleEnd)
    {
        double[] h = [0, 1, 0], v = [0, 0, 1], d = [1, 0, 0];
        var terrain = new ElevationPrinter.ElevationShadows.TerrainOcclusion(h, v, d);
        if (terrainCover)
            terrain.AddSurface([(0, 0), (8, 0), (8, 2), (0, 2)], new GeoFace { Normal = [-1, 0, 1] },
                [[5, 0, 0], [5, 8, 0], [7, 8, 2], [7, 0, 2]]);
        var outlines = new ElevationPrinter.ElevationShadows.PlantingOutlines(h, v, d, 0, null, terrain, farDepth);
        var tree = new ElevationPrinter.ElevationShadows.PlantingOutlines.Mesh(clipAtViewPlane: true);
        if (edgeOn)
        {
            List<double[]> baseFace = [[4, 0, 1], [8, 8, 1], [8, 0, 1]];
            outlines.AddFacet(tree, baseFace, [(0, 1), (8, 1), (0, 1)], new GeoFace { Normal = [0, 0, -1] },
                baseFace);
            List<double[]> upright = [[8, 0, 1], [8, 8, 1], [8, 8, 3]];
            outlines.AddFacet(tree, upright, [(0, 1), (8, 1), (8, 3)], new GeoFace { Normal = [-1, 0, 0] },
                upright);
        }
        else
        {
            List<double[]> face = [[4, 0, 1], [8, 8, 1], [8, 8, 3], [4, 0, 3]];
            outlines.AddFacet(tree, face, [(0, 1), (8, 1), (8, 3), (0, 3)],
                new GeoFace { Normal = [-2 / Math.Sqrt(5), 1 / Math.Sqrt(5), 0] }, face);
        }
        outlines.AddTree(tree);

        var edge = Assert.Single(outlines.Project([]), edge => edge.Y1 == 1 && edge.Y2 == 1);
        Assert.Equal((int)BuiltInCategory.OST_Planting, edge.CategoryId);
        Assert.Equal(0, Math.Min(edge.X1, edge.X2), 6);
        Assert.Equal(visibleEnd, Math.Max(edge.X1, edge.X2), 6);
    }

    [Theory]
    [InlineData(true, false, null, 10.0)]
    [InlineData(true, true, null, 6.0)]
    [InlineData(false, false, null, null)]
    [InlineData(true, false, 4.0, null)]
    public void Project_ClipsVisibleTerrainFoldsAndOmitsInteriorTriangulation(bool fold, bool covered,
        double? farDepth, double? visibleEnd)
    {
        var outlines = new ElevationPrinter.ElevationShadows.TerrainOutlines(
            [0, 1, 0], [0, 0, 1], [1, 0, 0], [-1, 0, 0], farDepth);
        outlines.AddSurface(new GeoFace { Normal = [-1, 0, 1] },
            [[5, 0, 5], [5, 10, 5], [0, 0, 0]], 901);
        outlines.AddSurface(new GeoFace { Normal = [fold ? 1 : -1, 0, 1] },
            [[5, 10, 5], [5, 0, 5], [10, 0, fold ? 0 : 10]], 901);
        if (covered)
            outlines.AddModelOccluder([(6, 4), (12, 4), (12, 7), (6, 7)], [1, 0, 0], [1, 6, 4], 1, null);

        var lines = outlines.Project([]).ToList();

        if (visibleEnd is not double end)
        {
            Assert.Empty(lines);
            return;
        }
        var edge = Assert.Single(lines);
        Assert.Equal((int)BuiltInCategory.OST_Topography, edge.CategoryId);
        Assert.False(edge.IsCut);
        Assert.Equal(0, Math.Min(edge.X1, edge.X2), 6);
        Assert.Equal(end, Math.Max(edge.X1, edge.X2), 6);
        Assert.Equal(5, edge.Y1, 6);
        Assert.Equal(5, edge.Y2, 6);
    }

    [Theory]
    [InlineData(false, true, false, false)]
    [InlineData(true, true, false, false)]
    [InlineData(true, true, true, false)]
    [InlineData(true, false, true, false)]
    [InlineData(true, true, true, true)]
    public void Project_KeepsExposedElevationTerrainPerimeterAcrossCoincidentCopies(
        bool elevationPerimeters, bool standalone, bool duplicate, bool skySideCovered)
    {
        var outlines = new ElevationPrinter.ElevationShadows.TerrainOutlines(
            [0, 1, 0], [0, 0, 1], [1, 0, 0], [0, 0, 0], null,
            elevationPerimeters: elevationPerimeters);
        var face = new GeoFace { Normal = [-1, 0, 1] };
        double[] bottom = [1, 0, 0], left = [5, 0, 4], right = [5, 8, 4], end = [1, 8, 0];
        outlines.AddSurface(face, [bottom, left, right], 901, standalone);
        if (duplicate) outlines.AddSurface(face, [right, bottom, left], 902, standalone);
        outlines.AddSurface(face, [bottom, right, end], 901, standalone);
        if (skySideCovered) outlines.AddSurface(face, [[8, 2, 4], [8, 4, 4], [10, 2, 6]], 903);
        outlines.AddModelOccluder([(4, 3), (10, 3), (10, 5), (4, 5)], [1, 0, 0], [1, 4, 3], 1, null);

        var lines = outlines.Project([]).ToList();

        if (!elevationPerimeters || !standalone)
        {
            Assert.Empty(lines);
            return;
        }
        Assert.DoesNotContain(lines, edge => Math.Min(edge.Y1, edge.Y2) == 0 && Math.Max(edge.Y1, edge.Y2) == 4
            && Math.Min(edge.X1, edge.X2) == 0 && Math.Max(edge.X1, edge.X2) == 8);
        var top = Assert.Single(lines, edge => edge.Y1 == 4 && edge.Y2 == 4);
        Assert.Equal(0, Math.Min(top.X1, top.X2), 6);
        Assert.Equal(skySideCovered ? 2 : 4, Math.Max(top.X1, top.X2), 6);
    }

    [Theory]
    [InlineData(true, true, null, true)]
    [InlineData(true, true, 4.0, false)]
    [InlineData(false, true, null, false)]
    [InlineData(true, false, null, false)]
    public void Project_ClipsTheExposedTerrainPerimeterInSections(
        bool standalone, bool frontFacing, double? farDepth, bool visible)
    {
        var outlines = new ElevationPrinter.ElevationShadows.TerrainOutlines(
            [0, 1, 0], [0, 0, 1], [1, 0, 0], [0, 0, 0], farDepth, sectionPerimeters: true);
        var terrain = new GeoFace { Normal = [frontFacing ? -1 : 1, 0, 1] };
        double baseDepth = frontFacing ? 1 : 5;
        double topDepth = frontFacing ? 5 : 1;
        double[] bottom = [baseDepth, 0, 0], topRight = [topDepth, 8, 4];
        outlines.AddSurface(terrain, [bottom, [topDepth, 0, 4], topRight], 901, standalone);
        outlines.AddSurface(terrain, [bottom, topRight, [baseDepth, 8, 0]], 901, standalone);
        outlines.AddModelOccluder([(4, 3), (10, 3), (10, 5), (4, 5)], [1, 0, 0], [1, 4, 3], 1, null);

        var lines = outlines.Project([]).ToList();

        Assert.All(lines, edge => Assert.True(edge.X1 == edge.X2 || edge.Y1 == edge.Y2));
        var top = lines.Where(edge => edge.Y1 == 4 && edge.Y2 == 4);
        if (!visible)
        {
            Assert.Empty(top);
            return;
        }
        var edge = Assert.Single(top);
        Assert.Equal(0, Math.Min(edge.X1, edge.X2), 6);
        Assert.Equal(4, Math.Max(edge.X1, edge.X2), 6);
        Assert.Equal((int)BuiltInCategory.OST_Topography, edge.CategoryId);
        Assert.False(edge.IsCut);
    }

    [Theory]
    [InlineData(901, false, false, true)]
    [InlineData(902, false, false, false)]
    [InlineData(901, true, false, false)]
    [InlineData(901, false, true, true)]
    public void Project_KeepsOnlyPadMeshPerimeterOnTheConstrainedTerrain(
        int surfaceId, bool adjacentFace, bool skyPerimeter, bool expected)
    {
        var outlines = new ElevationPrinter.ElevationShadows.TerrainOutlines(
            [0, 1, 0], [0, 0, 1], [1, 0, 0], [0, 0, 0], null, elevationPerimeters: skyPerimeter);
        static double[] World(double x, double y, double z) =>
            [x * FeetToMillimetres, y * FeetToMillimetres, z * FeetToMillimetres];

        outlines.AddPadBoundary(surfaceId,
        [
            new GeoFace { Normal = [-1, 0, 0], OuterVertices = [[5, 0, 5], [5, 10, 5], [5, 0, 2]] },
            new GeoFace { Normal = [-1, 0, 0], OuterVertices = [[5, 0, 2], [5, 10, 5], [5, 10, 2]] },
        ]);
        var terrain = new GeoFace { Normal = [-1, 0, 1] };
        outlines.AddSurface(terrain, [World(5, 0, 5), World(5, 10, 5), World(1, 0, 1)], 901);
        if (adjacentFace)
            outlines.AddSurface(terrain, [World(5, 10, 5), World(5, 0, 5), World(9, 0, 9)], 901);
        if (skyPerimeter)
            outlines.AddSurface(terrain, [World(10, 0, 5), World(10, 10, 5), World(13, 0, 8)], 903);

        var strokes = outlines.Project([]).Where(edge => !skyPerimeter || edge.Y1 == edge.Y2).ToList();

        if (!expected)
        {
            Assert.Empty(strokes);
            return;
        }
        var edge = Assert.Single(strokes);
        Assert.Equal(0, Math.Min(edge.X1, edge.X2), 6);
        Assert.Equal(10 * FeetToMillimetres, Math.Max(edge.X1, edge.X2), 6);
        Assert.Equal(5 * FeetToMillimetres, edge.Y1, 6);
        Assert.Equal(edge.Y1, edge.Y2, 6);
        Assert.False(edge.IsCut);
    }

    [Fact]
    public void Project_OmitsTheTerrainPadBoundaryWhereTheSkirtIsEdgeOn()
    {
        var outlines = new ElevationPrinter.ElevationShadows.TerrainOutlines(
            [0, 1, 0], [0, 0, 1], [1, 0, 0], [0, 0, 0], null);
        static double[] World(double x, double y, double z) =>
            [x * FeetToMillimetres, y * FeetToMillimetres, z * FeetToMillimetres];
        outlines.AddPadBoundary(901,
        [
            new GeoFace { Normal = [0, 1, 0], OuterVertices = [[5, 0, 5], [10, 0, 6], [5, 0, 2]] },
        ]);
        outlines.AddSurface(new GeoFace { Normal = [-1, -1, 5] },
            [World(5, 0, 5), World(10, 0, 6), World(5, 10, 7)], 901);

        Assert.Empty(outlines.Project([]));
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 60)]
    public void Project_ClipsTerrainShadowBehindNearerTerrain(bool foreground, double firstVisibleX)
    {
        var projector = new ElevationPrinter.ElevationShadows([1, 0, 0], [0, 0, 1], [0, 1, 0], 1, 1, 0.4);
        var face = new GeoFace { Normal = [0, -1, 0.25] };
        List<(double X, double Y)> receiver = [(0, 0), (100, 0), (100, 100), (0, 100)];
        projector.AddTerrainReceiver(receiver, face, [[0, 200, 0], [100, 200, 0], [100, 225, 100], [0, 225, 100]]);
        if (foreground)
            projector.AddTerrainReceiver([(0, 0), (60, 0), (60, 100), (0, 100)], face,
                [[0, 100, 0], [60, 100, 0], [60, 125, 100], [0, 125, 100]]);
        projector.AddCaster(new GeoFace(), [[50, 150, 50], [150, 150, 50], [175, 150, 175], [75, 150, 175]]);

        var shadow = Assert.Single(projector.Project(0)!);
        Assert.Same(receiver, shadow.Key);
        var ring = Assert.Single(shadow.Value.Rings);
        Assert.Equal(firstVisibleX, ring.Min(p => p.X), 6);
        Assert.Equal(100, ring.Max(p => p.X), 6);
        Assert.Equal((100 - firstVisibleX) * 100, PlanPrinter.SignedArea(ring), 6);
    }

    [Fact]
    public void Project_ClipsModelCastersOnTerrainAndKeepsOffscreenPlantCasters()
    {
        var projector = new ElevationPrinter.ElevationShadows([1, 0, 0], [0, 0, 1], [0, 1, 0], 0, 0, 0.4);
        var face = new GeoFace { Normal = [0, -1, 0] };
        List<(double X, double Y)> terrain = [(0, 0), (100, 0), (100, 100), (0, 100)];
        projector.AddTerrainReceiver(terrain, face, [[0, 200, 0], [100, 200, 0], [100, 200, 100], [0, 200, 100]]);
        projector.AddCaster(face, [[0, -50, 0], [100, 50, 0], [100, 50, 100], [0, -50, 100]], clipOnTerrain: true);
        projector.AddCaster(face, [[5, -100, 0], [25, -100, 0], [25, -100, 100], [5, -100, 100]],
            planting: true, groundOnly: true);

        var shadow = Assert.Single(projector.Project(0)!);
        Assert.Same(terrain, shadow.Key);
        var rings = shadow.Value.Rings.OrderBy(ring => ring.Min(p => p.X)).ToArray();
        Assert.Equal(2, rings.Length);
        Assert.Equal(5, rings[0].Min(p => p.X), 6);
        Assert.Equal(25, rings[0].Max(p => p.X), 6);
        Assert.Equal(50, rings[1].Min(p => p.X), 6);
        Assert.Equal(100, rings[1].Max(p => p.X), 6);
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public void Project_KeepsOffscreenRpcShadowsOnEligiblePlanting(
        bool wholeCasterOutside, bool rpcReceiver, bool shaded)
    {
        var projector = new ElevationPrinter.ElevationShadows([1, 0, 0], [0, 0, 1], [0, 1, 0], 0, 0, 0.4);
        var face = new GeoFace { Normal = [0, -1, 0] };
        List<(double X, double Y)> panel = [(0, 0), (100, 0), (0, 100)];
        projector.AddCaster(face, [[0, -50, 0], [100, -50, 0], [0, -50, 100]],
            planting: true, groundOnly: true, castsOnVisiblePlanting: wholeCasterOutside);
        projector.AddVisibleFacet(panel, face, [[0, 100, 0], [100, 100, 0], [0, 100, 100]],
            planting: true, receivesOffscreenPlantShadows: rpcReceiver);
        projector.AddReceiver([(0, 0), (100, 0), (0, 100)], face, 200);

        var shadows = projector.Project(0);

        if (shaded)
        {
            var result = Assert.Single(shadows!);
            Assert.Same(panel, result.Key);
            Assert.Equal(5000, result.Value.Rings.Sum(PlanPrinter.SignedArea), 6);
        }
        else
            Assert.Null(shadows);
    }

    [Theory]
    [InlineData(2, 1, true, false, 5000)]
    [InlineData(2, -1, true, false, 5000)]
    [InlineData(1, 1, true, false, 5000)]
    [InlineData(2, 1, true, true, 2500)]
    [InlineData(0, 1, true, false, 0)]
    [InlineData(2, 1, false, false, 0)]
    public void Project_ShadesOnlyTheVisibleUnlitBillboardFacet(double shift, int winding, bool billboard,
        bool covered, double area)
    {
        var projector = new ElevationPrinter.ElevationShadows([1, 0, 0], [0, 0, 1], [0, 1, 0], shift, 1, 0.4);
        List<(double X, double Y)> receiver = [(0, 0), (100, 0), (0, 100)];
        var face = new GeoFace { Normal = [-winding, -winding, 0] };
        projector.AddVisibleFacet(receiver, face, [[0, 200, 0], [100, 100, 0], [0, 200, 100]],
            twoSidedBillboard: billboard);
        if (covered)
            projector.AddVisibleFacet([(0, 0), (50, 0), (0, 100)], new GeoFace { Normal = [0, -1, 0] },
                [[0, 60, 0], [50, 60, 0], [0, 60, 100]]);

        var shadows = projector.Project(0);
        if (area == 0)
        {
            Assert.Null(shadows);
            return;
        }
        var shade = Assert.IsType<ElevationPrinter.CastShadow>(shadows?.GetValueOrDefault(receiver));
        Assert.Equal(0.4, shade.Light);
        Assert.Equal(area, shade.Rings.Sum(PlanPrinter.SignedArea), 6);
    }

    [Theory]
    [InlineData(false, 60, 2500)]
    [InlineData(false, 300, 5000)]
    [InlineData(true, 60, 2500)]
    public void ClipSiteFacets_KeepsBillboardFillInFrontOfModelAndBehindPlanting(bool planting,
        double coverDepth, double area)
    {
        var projector = new ElevationPrinter.ElevationShadows([1, 0, 0], [0, 0, 1], [0, 1, 0], 2, 1, 0.4);
        List<(double X, double Y)> receiver = [(0, 0), (100, 0), (0, 100)];
        var face = new GeoFace { Normal = [-1, -1, 0] };
        projector.AddVisibleFacet(receiver, face, [[0, 200, 0], [100, 100, 0], [0, 200, 100]],
            twoSidedBillboard: true);
        projector.AddModelOccluder(receiver, face.Normal, [0, 200, 0], 200, null);
        List<(double X, double Y)> cover = [(0, 0), (50, 0), (0, 100)];
        var coverFace = new GeoFace { Normal = [0, -1, 0] };
        if (planting)
            projector.AddVisibleFacet(cover, coverFace, [[0, coverDepth, 0], [50, coverDepth, 0], [0, coverDepth, 100]],
                planting: true);
        else
            projector.AddModelOccluder(cover, coverFace.Normal, [0, coverDepth, 0], coverDepth, null);

        var site = Assert.IsType<ElevationPrinter.VisibleSiteFacets>(
            projector.ClipSiteFacets(projector.Project(0)));
        Assert.Contains(receiver, site.Sources);
        Assert.Equal(area + (planting ? 2500 : 0), site.Rings.Sum(PlanPrinter.SignedArea), 6);
        Assert.Equal(area, site.Shade.Sum(PlanPrinter.SignedArea), 6);
    }

    [Fact]
    public void ClipProjectedEdgesBehindPlanting_KeepsForegroundAndAnnotationStrokes()
    {
        var outlines = new ElevationPrinter.ElevationShadows.PlantingOutlines([1, 0, 0], [0, 0, 1], [0, 1, 0], 0, null);
        var tree = new ElevationPrinter.ElevationShadows.PlantingOutlines.Mesh(clipAtViewPlane: true);
        List<double[]> corners = [[25, 30, 0], [75, 30, 0], [50, 30, 100]];
        outlines.AddFacet(tree, corners, [(25, 0), (75, 0), (50, 100)], new GeoFace { Normal = [0, -1, 0] }, corners);
        outlines.AddTree(tree);
        var pad = new ElevationPrinter.CollectedEdge(0, 20, 100, 20, 60, 60, 0, -1, 0, 0, 0, 0,
            CategoryId: (int)BuiltInCategory.OST_BuildingPad, NearDepth: 60);
        var foreground = pad with { NearDepth = 10 };
        var annotation = pad with { ViewLineStyleId = 1 };
        var cut = pad with { IsCut = true };

        var visible = outlines.ClipProjectedEdges([pad, foreground, annotation, cut]);

        Assert.Collection(visible,
            first => { Assert.Equal(0, first.X1, 6); Assert.Equal(30, first.X2, 6); },
            second => { Assert.Equal(70, second.X1, 6); Assert.Equal(100, second.X2, 6); },
            stroke => Assert.Same(foreground, stroke),
            stroke => Assert.Same(annotation, stroke),
            stroke => Assert.Same(cut, stroke));
    }

    [Theory]
    [InlineData(50, 60)]
    [InlineData(150, 0)]
    public void ClipSiteFacets_ClipsPlantingFillAndShadeBehindNearerTerrain(double depth, double left)
    {
        var projector = new ElevationPrinter.ElevationShadows([1, 0, 0], [0, 0, 1], [0, 1, 0], 0, 0, 0.4);
        var face = new GeoFace { Normal = [0, -1, 0] };
        List<(double X, double Y)> plant = [(0, 0), (100, 0), (100, 100), (0, 100)];
        projector.AddVisibleFacet(plant, face, [[0, 100, 0], [100, 100, 0], [100, 100, 100], [0, 100, 100]],
            planting: true);
        projector.AddTerrainReceiver([(0, 0), (60, 0), (60, 100), (0, 100)], face,
            [[0, depth, 0], [60, depth, 0], [60, depth, 100], [0, depth, 100]]);

        var site = Assert.IsType<ElevationPrinter.VisibleSiteFacets>(
            projector.ClipSiteFacets(new() { [plant] = new(0.4, [plant], []) }));
        Assert.Contains(plant, site.Sources);
        Assert.Equal(left, Assert.Single(site.Rings).Min(point => point.X), 6);
        Assert.Equal(left, Assert.Single(site.Shade).Min(point => point.X), 6);
        Assert.Equal((100 - left) * 100, site.Shade.Sum(PlanPrinter.SignedArea), 6);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(-1)]
    public void Project_ShadesTheUnlitSideOfARoundShaft(double shift)
    {
        var projector = new ElevationPrinter.ElevationShadows([1, 0, 0], [0, 0, 1], [0, 1, 0], shift, 1, 0.4);
        List<(double X, double Y)> face = [(-100, 0), (100, 0), (100, 300), (-100, 300)];
        projector.AddReceiver(face, new GeoFace { Normal = [0, -1, 0] }, 50, roundShaft: true);

        var shadows = projector.Project(0);
        if (shift == 0)
        {
            Assert.Null(shadows);
            return;
        }
        var shadow = Assert.Single(shadows!);
        Assert.Same(face, shadow.Key);
        var shade = Assert.Single(shadow.Value.Rings);
        double tangent = 100 / Math.Sqrt(2);
        Assert.Equal(shift > 0 ? -100 : tangent, shade.Min(p => p.X), 6);
        Assert.Equal(shift > 0 ? -tangent : 100, shade.Max(p => p.X), 6);
    }

    [Theory]
    [InlineData(true, -2, -1, true)]
    [InlineData(true, -2, 0, false)]
    [InlineData(true, -2, 1, false)]
    [InlineData(false, -2, -1, false)]
    public void HeaderOutlineIsBeforePlane_UsesTheSavedOutlineOnly(
        bool headerOutline, double minDepth, double maxDepth, bool beforeView)
    {
        var plant = new Element
        {
            BoundingBox = [0, minDepth, 0, 1, maxDepth, 1],
            BoundingBoxIsHeaderOutline = headerOutline,
        };

        Assert.Equal(beforeView, ElevationPrinter.HeaderOutlineIsBeforePlane(plant, [0, 1, 0], 0));
        Assert.Equal(beforeView, ElevationPrinter.HeaderOutlineIsBeforePlane(plant, [0, -1, 0],
            -(minDepth + maxDepth) * FeetToMillimetres));
    }

    [Theory]
    [InlineData(-1, true, false)]
    [InlineData(0, true, true)]
    [InlineData(1, true, true)]
    [InlineData(1, false, false)]
    public void Project_UsesEligiblePlantFacesDirectedIntoTheViewForTheSoilCut(
        int facing, bool castsOnSoilCut, bool shadesSoil)
    {
        var projector = new ElevationPrinter.ElevationShadows([1, 0, 0], [0, 0, 1], [0, 1, 0], 1, 1, 0.4);
        var soil = projector.AddSoilCutReceiver((-500, -500, 500, 500), 0, -200)!;
        List<(double X, double Y)> terrain = [(-500, -500), (500, -500), (500, 500), (-500, 500)];
        projector.AddTerrainReceiver(terrain, new GeoFace { Normal = [0, -1, 0] },
            [[-500, 200, -500], [500, 200, -500], [500, 200, 500], [-500, 200, 500]]);
        var normal = facing == 0 ? new[] { 1d, 0, 0 } : new[] { 0d, facing, 0 };
        List<double[]> corners = facing == 0
            ? [[0, -140, 120], [0, -60, 120], [0, -60, 180], [0, -140, 180]]
            : [[-40, -100, 120], [40, -100, 120], [40, -100, 180], [-40, -100, 180]];
        projector.AddCaster(new GeoFace { Normal = normal }, corners, siteOnly: true, planting: true,
            castsOnSoilCut: castsOnSoilCut);

        var shadows = Assert.IsType<Dictionary<List<(double X, double Y)>, ElevationPrinter.CastShadow>>(projector.Project(0));
        Assert.True(shadows.ContainsKey(terrain));
        Assert.Equal(shadesSoil, shadows.ContainsKey(soil));
    }

    [Fact]
    public void DrawContent_ProjectsForegroundShadowsOntoTheSoilCutUnderTheHatch()
    {
        var projector = ElevationPrinter.ElevationShadows.Create((3 * Math.PI / 4, Math.Atan(Math.Sqrt(0.5)), 1, 60),
            [1, 0, 0], [0, 0, 1], [0, 1, 0])!;
        var crop = (-500d, -200d, 500d, 300d);
        var receiver = projector.AddSoilCutReceiver(crop, 0, -100)!;
        projector.AddCaster(new GeoFace(), [[-40, -100, 120], [40, -100, 120], [40, -100, 180], [-40, -100, 180]],
            planting: true);
        projector.AddCaster(new GeoFace(), [[-40, 100, 120], [40, 100, 120], [40, 100, 180], [-40, 100, 180]],
            planting: true);
        projector.AddCaster(new GeoFace(), [[-80, -100, 120], [80, -100, 120], [80, -100, 180], [-80, -100, 180]]);
        var shadow = Assert.Single(projector.Project(0)!).Value;
        var ring = Assert.Single(shadow.Rings);
        Assert.Equal(-140, ring.Min(p => p.X), 6);
        Assert.Equal(-60, ring.Max(p => p.X), 6);
        Assert.Equal(20, ring.Min(p => p.Y), 6);
        Assert.Equal(80, ring.Max(p => p.Y), 6);
        Assert.Equal(-100, receiver.Min(p => p.Y), 6);
        Assert.Null(projector.AddSoilCutReceiver(crop, 0, 350));

        var terrain = new ElevationPrinter.TerrainHatch(0, 0, -100,
            [new(-300, 100, 300, 100, 0, 0, -1, -1, 0, 0, 0, 0)],
            [new(0, 0, 0, 0, 0.01, [0.01, 0.02])], Shadow: shadow);
        var content = ElevationPrinter.Collect(Document(WallWithFace(600)), "south")!;
        var page = new PdfDocument().AddPage(PdfPageSize.A4);
        ElevationPrinter.DrawContent(page, content with { GroundHatch = terrain }, 100, 10, 10, clipRect: crop);
        int fill = page.Content.IndexOf("0.4 g\n", StringComparison.Ordinal);
        Assert.True(fill > page.Content.IndexOf("W n", StringComparison.Ordinal) && page.Content.Contains("W n"));
        Assert.True(page.Content.IndexOf("/Pattern cs", StringComparison.Ordinal) > fill);
    }


    [Fact]
    public void Collect_ReturnsNullWithoutAFace()
    {
        Assert.Null(ElevationPrinter.Collect(Document(), "south"));
    }

    [Theory]
    [InlineData(true, "discovered", -2)]
    [InlineData(false, "discovered", -5)]
    [InlineData(true, "symbolClass", -2)]
    [InlineData(false, "symbolClass", -5)]
    [InlineData(true, "symbolFlag", -2)]
    [InlineData(false, "symbolFlag", -5)]
    public void Collect_LeavesRecordsThatPlaceNothingOutOfEveryViewOfAnExactElementTable(bool exactTable,
        string kind, int inkedFaceX)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        var wall = QuadWall(901, [[2, 1, 0], [2, 2, 0], [2, 2, 1], [2, 1, 1]], [1, 0, 0]);
        // Geometry in front of the wall that is not a placed element: the host wall of an embedded family document,
        // or a family type drawn in its own coordinates. Without an exact table it stays and covers the wall.
        var stray = QuadWall(902, [[5, 0, -1], [5, 4, -1], [5, 4, 2], [5, 0, 2]], [1, 0, 0]);
        if (kind == "discovered") stray.IsDiscovered = true;
        else if (kind == "symbolFlag") stray.NativeIsSymbol = true;
        else
        {
            stray.NativeRootClassName = "FamilySymbol";
            stray.NativeRootClassChain = ["FamilySymbol"];
        }
        var document = Document(view, wall, stray);
        document.RawData.ElemTableIsExact = exactTable;

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        Assert.Equal(4, content.Edges.Count);
        Assert.All(content.Edges, edge => Assert.Equal(inkedFaceX * FeetToMillimetres, edge.MidDepth, 6));
    }

    [Fact]
    public void Collect_IgnoresDiscoveredLightSourceConstructionFaces()
    {
        var helper = WallWithFace(17);
        helper.CategoryId = (int)BuiltInCategory.OST_LightingFixtureSource;
        helper.IsDiscovered = true;

        Assert.Null(ElevationPrinter.Collect(Document(helper), "south"));
    }

    [Theory]
    [InlineData(0, 4, 8)]
    [InlineData(1, 6, 4)]
    [InlineData(2, 0, 0)]
    public void Collect_SectionKeepsTheExposedNearEdgesOfALightingFixture(int cover, int edgeCount,
        double horizontalLength)
    {
        const int fixtureCategory = (int)BuiltInCategory.OST_LightingFixtures;
        var view = SectionView(900, [0, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        var fixture = QuadWall(601, [[-3, 0, 1], [-3, 4, 1], [-3, 4, 2], [-3, 0, 2]], [-1, 0, 0], fixtureCategory);
        fixture.Geometry!.Faces.Add(QuadWall(602, [[-2, 0, 1], [-2, 4, 1], [-2, 4, 2], [-2, 0, 2]],
            [1, 0, 0]).Geometry!.Faces[0]);
        var column = QuadWall(603, [[-1, 2 - cover, 0], [-1, 2 + cover, 0],
            [-1, 2 + cover, 3], [-1, 2 - cover, 3]], [1, 0, 0], (int)BuiltInCategory.OST_StructuralColumns);
        column.Geometry!.Faces[0].PlaneSurface = true;
        var document = cover == 0 ? Document(view, fixture) : Document(view, fixture, column);

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;
        var edges = content.Edges.Where(edge => edge.CategoryId == fixtureCategory).ToList();

        Assert.Equal(edgeCount, edges.Count);
        Assert.All(edges, edge => Assert.Equal(2 * FeetToMillimetres, edge.MidDepth, 6));
        Assert.Equal(horizontalLength * FeetToMillimetres,
            edges.Where(edge => edge.Y1 == edge.Y2).Sum(edge => Math.Abs(edge.X2 - edge.X1)), 6);
    }

    [Theory]
    [InlineData(0, null, false)]
    [InlineData(0x787878, null, false)]
    [InlineData(0xf0f0f0, null, false)]
    [InlineData(0x787878, 15d, true)]
    [InlineData(0x787878, 22d, false)]
    public void Collect_ShadesAFixtureThroughTheSectionOpening(int materialColor, double? wallX, bool hasShadow)
    {
        var view = SectionView(900, [20, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 50);
        view.ViewCrop = new ViewCropFrame(20, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -1, -1, 5, 5, true);
        var material = new Element
        {
            Id = 901, HasShadingAppearance = true, SerializedMaterialUsesRenderAppearance = false,
            SerializedMaterialTransparency = 0,
        };
        Add(material, BuiltInParameter.MATERIAL_PARAM_COLOR, StorageType.Integer, materialColor);
        var fixture = QuadWall(902, [[8, 1, 1], [8, 3, 1], [8, 3, 2], [8, 1, 2]], [1, 0, 0],
            (int)BuiltInCategory.OST_LightingFixtures);
        var face = Assert.Single(fixture.Geometry!.Faces);
        face.PlaneSurface = true;
        face.NestedRenderStyleId = material.Id;
        var document = Document(view, fixture, material);
        if (wallX is double x)
        {
            var wall = QuadWall(903, [[x, -20, -20], [x, 20, -20], [x, 20, 20]], [-1, 0, 0]);
            Assert.Single(wall.Geometry!.Faces).PlaneSurface = true;
            document = Document(view, fixture, material, wall);
        }
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        document.RawData.ViewAmbientFractions = new Dictionary<int, double> { [view.Id] = 0.5 };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        var projected = Assert.Single(content.Faces, face => Math.Abs(face.Depth + 8 * FeetToMillimetres) < 1e-6);
        Assert.Equal(253 / 255d, content.FaceFills![projected.Points]);
        Assert.Equal(hasShadow, content.AmbientTones?.ContainsKey(projected.Points) == true);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Collect_FineSectionShadesProjectedLightingFixturesWithTerrain(bool callout, bool terrainVisible)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 50);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, 3);
        view.ViewCrop = new(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -1, -1, 5, 5, true);
        var fixture = QuadWall(901, [[0, 0, 0], [0, 4, 0], [0, 4, 2], [0, 0, 2]],
            [1, 0, 0], (int)BuiltInCategory.OST_LightingFixtures);
        Assert.Single(fixture.Geometry!.Faces).PlaneSurface = true;
        var terrain = QuadWall(902, [[5, -40, -2.5], [9.5, -40, 2], [9.5, 40, 2], [5, 40, -2.5]],
            [-1, 0, 1], (int)BuiltInCategory.OST_Topography);
        Assert.Single(terrain.Geometry!.Faces).PlaneSurface = true;
        var document = Document(view, fixture, terrain);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        document.RawData.ViewAmbientFractions = new Dictionary<int, double> { [view.Id] = 0.5 };
        if (callout)
        {
            view.SectionViewerId = 904;
            document.RawData.SectionViews = new Dictionary<int, (int, double, IReadOnlyList<double[]>?)>
                { [904] = (909, 20, null) };
            document.RawData.OpaqueViewsWithSurfacePatterns = new HashSet<int> { view.Id };
            document.RawData.ViewAmbientLight = new Dictionary<int, double> { [view.Id] = 0.5 };
        }
        if (!terrainVisible)
            document.RawData.ViewHiddenCategories = new Dictionary<int, HashSet<int>>
                { [view.Id] = [(int)BuiltInCategory.OST_Topography] };

        var section = ElevationPrinter.Collect(document, "section", planeView: view, viewportScale: callout ? 20 : 50)!;

        var points = Assert.Single(section.Faces).Points;
        Assert.Equal(253 / 255d, section.FaceFills![points]);
        var shade = section.AmbientTones?.GetValueOrDefault(points);
        Assert.Equal(terrainVisible, shade?.Image.Rgb.Any(channel => channel < 253) == true);
    }

    [Theory]
    [InlineData(20, 3, true)]
    [InlineData(100, 3, true)]
    [InlineData(100, 2, false)]
    public void Collect_FineSectionShowsAThinLightingFixtureSuspension(int scale, int detail, bool visible)
    {
        var view = SectionView(900, [0, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, scale);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, detail);
        var fixture = QuadWall(601, [[-2, 0, 1], [-2, 0.01, 1], [-2, 0.01, 2], [-2, 0, 2]],
            [1, 0, 0], (int)BuiltInCategory.OST_LightingFixtures);

        fixture.Geometry!.Faces.Add(new()
        {
            Normal = [1, 0, 0], PlaneSurface = true,
            OuterVertices = [[-2, -0.5, 0.7], [-2, 0.5, 0.7], [-2, 0.5, 1], [-2, -0.5, 1]],
        });
        var document = Document(view, fixture);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        Assert.Equal(visible, content.Edges.Any(edge => edge.CategoryId == fixture.CategoryId
            && edge.X1 == edge.X2 && Math.Abs(Math.Abs(edge.Y2 - edge.Y1) - FeetToMillimetres) < 1e-6));
    }

    [Theory]
    [InlineData(3, true, true)]
    [InlineData(2, true, false)]
    [InlineData(3, false, false)]
    [InlineData(3, true, true, true)]
    public void Collect_FineOverviewKeepsTheOutlineOfASmallClosedPlumbingFixture(
        int detail, bool closed, bool visible, bool transparent = false)
    {
        var view = SectionView(900, [0, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, detail);
        const int sides = 20;
        const double radius = 0.035;
        var ring = Enumerable.Range(0, sides).Select(i =>
        {
            double angle = i * Math.Tau / sides;
            return new[] { -2 + radius * Math.Cos(angle), radius * Math.Sin(angle), 1d };
        }).ToList();
        var top = ring.Select(point => new[] { point[0], point[1], 2d }).ToList();
        var faces = Enumerable.Range(0, sides).Select(i =>
        {
            int next = (i + 1) % sides;
            double angle = (i + 0.5) * Math.Tau / sides;
            return new GeoFace
            {
                OuterVertices = [ring[i], ring[next], top[next], top[i]],
                Normal = [Math.Cos(angle), Math.Sin(angle), 0], GeometryNode = 11, MeshMarker = 1,
            };
        }).ToList();
        faces.Add(new() { OuterVertices = [.. ring.AsEnumerable().Reverse()], Normal = [0, 0, -1], PlaneSurface = true });
        faces.Add(new() { OuterVertices = top, Normal = [0, 0, 1], PlaneSurface = true });
        var fixture = new Element
        {
            Id = 601, CategoryId = (int)BuiltInCategory.OST_PlumbingFixtures,
            Geometry = new() { Faces = faces, BrepSolids = [new() { IsClosed = closed, FaceIndices = [.. Enumerable.Range(0, faces.Count)] }] },
        };
        fixture.Geometry.MeshNodes = [new GeometryNode(11, 0,
        [
            new BrFace
            {
                Marker = 1, SurfaceKind = SurfaceKind.Cylinder, Loops = [],
                Cylinder = new() { Origin = [-2, 0, 1], Axis = [0, 0, 1], Ref = [1, 0, 0],
                    Radius = radius, UScale = 1, HeightLo = 0, HeightHi = 1, AngleLo = 0, AngleHi = Math.Tau },
            },
        ], 1)];
        var backing = QuadWall(602, [[-4, -1, 0], [-4, 1, 0], [-4, 1, 1.5], [-4, -1, 1.5]], [1, 0, 0]);
        var foreground = QuadWall(603, [[-1, -0.02, 0.05], [-1, 0.02, 0.05], [-1, 0.02, 1.25], [-1, -0.02, 1.25]],
            [1, 0, 0]);
        var material = new Element { Id = 604, SerializedMaterialTransparency = transparent ? 0.5 : 0 };
        foreach (var face in faces) face.RenderStyleId = material.Id;
        var document = Document(view, fixture, backing, foreground, material);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };

        var section = ElevationPrinter.Collect(document, "section", planeView: view)!;
        var verticals = section.Edges.Where(edge => edge.CategoryId == fixture.CategoryId
            && Math.Abs(Math.Abs(edge.Y2 - edge.Y1) - FeetToMillimetres) < 1e-6).ToList();
        Assert.Equal(visible ? 2 : 0, verticals.Count);
        Assert.All(verticals, edge => Assert.Equal(radius * FeetToMillimetres, Math.Abs(edge.X1), 6));
        var behind = section.Edges.Where(edge => edge.CategoryId == (int)BuiltInCategory.OST_Walls
            && edge.Y1 == 1.5 * FeetToMillimetres && edge.Y1 == edge.Y2).ToList();
        bool hidesBacking = visible && !transparent;
        Assert.Equal(hidesBacking ? 2 : 1, behind.Count);
        if (hidesBacking)
        {
            Assert.Equal(-radius * FeetToMillimetres, behind.Where(e => e.X1 < 0).Max(e => Math.Max(e.X1, e.X2)), 6);
            Assert.Equal(radius * FeetToMillimetres, behind.Where(e => e.X1 > 0).Min(e => Math.Min(e.X1, e.X2)), 6);
        }
        var inFront = Assert.Single(section.Edges, edge => edge.CategoryId == (int)BuiltInCategory.OST_Walls
            && edge.Y1 == 1.25 * FeetToMillimetres && edge.Y1 == edge.Y2);
        Assert.Equal(0.04 * FeetToMillimetres, Math.Abs(inFront.X2 - inFront.X1), 6);
    }

    [Theory]
    [InlineData(BuiltInCategory.OST_Topography, false, false, true)]
    [InlineData(BuiltInCategory.OST_Topography, true, false, false)]
    [InlineData(BuiltInCategory.OST_Floors, false, false, true)]
    [InlineData(BuiltInCategory.OST_Floors, false, true, false)]
    public void Collect_FineSectionUsesPlacedPlanarGeometryToShadeNearbyWalls(BuiltInCategory category,
        bool discovered, bool warped, bool shaded)
    {
        var view = SectionView(900, [0, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 50);
        view.ViewCrop = new ViewCropFrame(0, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -5, -1, 5, 5, true);
        var wall = QuadWall(901, [[-4, -2, 0], [-4, 2, 0], [-4, 2, 2], [-4, -2, 2]], [1, 0, 0]);
        wall.Geometry!.Faces[0].PlaneSurface = true;
        var blocker = QuadWall(902, [[-4, -5, 0], [0, -5, 0], [0, 5, warped ? 0.1 : 0], [-4, 5, 0]],
            [0, 0, 1], (int)category);
        blocker.Geometry!.Faces[0].PlaneSurface = category == BuiltInCategory.OST_Topography;
        blocker.IsDiscovered = discovered;
        var document = Document(view, wall, blocker);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        document.RawData.ViewAmbientFractions = new Dictionary<int, double> { [view.Id] = 0.5 };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        if (shaded) Assert.True(Assert.Single(content.AmbientTones!).Value.Image.Rgb.Min() < 255);
        else Assert.Null(content.AmbientTones);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AmbientOcclusion_SoftensDistantBlockersOnlyForReceiversWithDistanceFalloff(bool distanceFalloff)
    {
        byte[] Sample(float depth)
        {
            var ambient = new ElevationPrinter.AmbientOcclusion(0.5, (0, 0, 10, 10), binaryVisibility: true);
            ambient.AddReceiver([(0, 0), (10, 0), (10, 10), (0, 10)], null,
                System.Numerics.Vector3.Zero, -System.Numerics.Vector3.UnitZ, distanceFalloff: distanceFalloff);
            ambient.AddOccluder([new(-10000, -10000, depth), new(10000, -10000, depth),
                new(10000, 10000, depth), new(-10000, 10000, depth)], System.Numerics.Vector3.UnitZ);
            return Assert.Single(ambient.Calculate()!).Value.Image.Rgb;
        }

        var near = Sample(-25);
        var far = Sample(-200);
        if (distanceFalloff) Assert.True(far.Min() > near.Max());
        else Assert.Equal(near, far);
    }

    [Fact]
    public void AmbientOcclusion_BinaryTerrainVisibilityUsesTheSectionPlaneAsAVisibilityLimit()
    {
        Assert.Equal(Sample(-3000, true), Sample(-5000, true));
        Assert.True(Sample(-3000, false) < Sample(-5000, false));
        Assert.True(Sample(-5000, true) < Sample(-5000, false));
        Assert.Equal(255, Sample(-6500, true));

        static byte Sample(float depth, bool binaryVisibility)
        {
            var ambient = new ElevationPrinter.AmbientOcclusion(0.5, (0, 0, 10, 10), binaryVisibility: true);
            List<(double X, double Y)> surface = [(0, 0), (10, 0), (10, 10), (0, 10)];
            ambient.AddReceiver(surface, null, System.Numerics.Vector3.Zero, -System.Numerics.Vector3.UnitZ,
                sampleTerrainToSectionPlane: true, binaryTerrainVisibility: binaryVisibility);
            ambient.AddOccluder([new(-100000, -100000, depth), new(100000, -100000, depth),
                new(100000, 100000, depth), new(-100000, 100000, depth)], System.Numerics.Vector3.UnitZ, terrain: true);
            return ambient.Calculate(cutDepth: -6000)?.GetValueOrDefault(surface)?.Image.Rgb[0] ?? 255;
        }
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    public void AmbientOcclusion_CanLimitEdgeOnBlockersToHitsVisibleFromTheSection(
        bool coveredByForeground, bool checkVisibility, bool shaded)
    {
        var ambient = new ElevationPrinter.AmbientOcclusion(0.5, (0, 0, 10, 10));
        ambient.AddReceiver([(0, 0), (10, 0), (10, 10), (0, 10)], null,
            System.Numerics.Vector3.Zero, -System.Numerics.Vector3.UnitZ,
            visibleEdgeOccludersOnly: checkVisibility);
        ambient.AddOccluder([new(-15, -500, -40), new(-15, 500, -40),
            new(-15, 500, -500), new(-15, -500, -500)], System.Numerics.Vector3.UnitX);
        if (coveredByForeground)
            ambient.AddOccluder([new(-10000, -10000, -1800), new(10000, -10000, -1800),
                new(10000, 10000, -1800), new(-10000, 10000, -1800)], System.Numerics.Vector3.UnitZ);

        // The first plane can hide the side from the section even though it is too far away to shade the wall.
        var tones = ambient.Calculate(cutDepth: -2000);
        Assert.Equal(shaded, tones is { Count: > 0 });
    }

    [Theory]
    [InlineData(true, true, true, false)]
    [InlineData(true, true, false, true)]
    [InlineData(true, false, true, true)]
    [InlineData(false, true, true, true)]
    public void AmbientOcclusion_ScreensTheHiddenBackOfAClosedStairBody(
        bool closedStairFace, bool cutStairReceiver, bool coveredFromSection, bool castsShadow)
    {
        var ambient = new ElevationPrinter.AmbientOcclusion(0.5, (0, 0, 10, 10));
        var viewAxis = System.Numerics.Vector3.UnitZ;
        ambient.AddOccluder([new(-100, -100, -20), new(100, -100, -20),
            new(100, 100, -20), new(-100, 100, -20)], viewAxis, frontFaceOnly: closedStairFace);
        if (coveredFromSection)
            ambient.AddOccluder([new(-1000, -1000, -1800), new(1000, -1000, -1800),
                new(1000, 1000, -1800), new(-1000, 1000, -1800)], -viewAxis);
        List<(double X, double Y)> receiver = [(0, 0), (10, 0), (10, 10), (0, 10)];
        ambient.AddReceiver(receiver, null, System.Numerics.Vector3.Zero, -viewAxis, ignoreStairExitHits: true,
            ignoreEdgeOnHits: cutStairReceiver);

        Assert.Equal(castsShadow, ambient.Calculate(cutDepth: -2000)?.ContainsKey(receiver) == true);
    }

    [Theory]
    [InlineData(-15, true, false, false)]
    [InlineData(10, true, false, true)]
    [InlineData(-15, false, false, true)]
    [InlineData(-15, false, true, false)]
    [InlineData(10, false, true, true)]
    public void AmbientOcclusion_ScreensHiddenSlabEdgesBelowAnExteriorWallBase(
        float floorTop, bool coveredByForeground, bool coveredByCut, bool shaded)
    {
        const float cutDepth = -2000;
        var ambient = new ElevationPrinter.AmbientOcclusion(0.5, (0, 0, 10, 10));
        ambient.AddReceiver([(0, 0), (10, 0), (10, 10), (0, 10)], null,
            System.Numerics.Vector3.Zero, -System.Numerics.Vector3.UnitZ, exteriorWall: (10, cutDepth));
        ambient.AddOccluder([new(-500, -15, -40), new(500, -15, -40),
            new(500, -15, -500), new(-500, -15, -500)], System.Numerics.Vector3.UnitY, floorTop: floorTop);
        if (coveredByForeground)
            ambient.AddOccluder([new(-10000, -10000, -1800), new(10000, -10000, -1800),
                new(10000, 10000, -1800), new(-10000, 10000, -1800)], System.Numerics.Vector3.UnitZ);

        List<List<(double X, double Y)>>? cutCaps = coveredByCut
            ? [[(-500, -45), (500, -45), (500, -15), (-500, -15)]] : null;
        var tones = ambient.Calculate(cutCaps, cutDepth);
        Assert.Equal(shaded, tones is { Count: > 0 });
    }

    [Theory]
    [InlineData(6000, -3000, true)]
    [InlineData(2000, -3000, false)]
    [InlineData(6000, -2000, false)]
    public void AmbientOcclusion_ExtendsTheReachBelowAnExteriorWallBase(double cropSize, float cutDepth,
        bool shaded)
    {
        var ambient = new ElevationPrinter.AmbientOcclusion(0.5, (0, 0, cropSize, cropSize), binaryVisibility: true);
        ambient.AddReceiver([(0, 0), (10, 0), (10, 10), (0, 10)], null,
            System.Numerics.Vector3.Zero, -System.Numerics.Vector3.UnitZ, exteriorWall: (4, cutDepth));
        ambient.AddOccluder([new(-10000, -10000, -2200), new(10000, -10000, -2200),
            new(10000, 10000, -2200), new(-10000, 10000, -2200)], System.Numerics.Vector3.UnitZ);

        var tones = ambient.Calculate();
        if (shaded)
        {
            var pixels = Assert.Single(tones!).Value.Image.Rgb;
            Assert.All(pixels[..18], sample => Assert.Equal(255, sample));
            Assert.All(pixels[18..], sample => Assert.InRange(sample, (byte)189, (byte)254));
        }
        else
        {
            Assert.Null(tones);
        }
    }

    [Fact]
    public void AmbientOcclusion_ProjectedSectionLightReachesBeyondEdgeOnContactShadows()
    {
        byte contactOnly = Tone(withContact: true, casterDepth: -7000);
        byte openingOnly = Tone(withContact: false, casterDepth: -4000);
        byte both = Tone(withContact: true, casterDepth: -4000);

        Assert.InRange(contactOnly, (byte)1, (byte)254);
        Assert.InRange(openingOnly, (byte)1, (byte)254);
        Assert.True(both < contactOnly);
        Assert.True(both < openingOnly);
        Assert.Equal(255, Tone(withContact: false, casterDepth: -7000));
        Assert.Equal(openingOnly, Tone(withContact: true, casterDepth: -4000, cutWall: true));

        static byte Tone(bool withContact, float casterDepth, bool cutWall = false)
        {
            var ambient = new ElevationPrinter.AmbientOcclusion(0.5, (0, 0, 10, 10));
            var polygon = new List<(double X, double Y)> { (0, 0), (10, 0), (10, 10), (0, 10) };
            ambient.AddReceiver(polygon, null, System.Numerics.Vector3.Zero, -System.Numerics.Vector3.UnitZ,
                sampleProjectedSectionLight: true);
            if (withContact)
                ambient.AddOccluder([new(12, -6000, -1), new(12, 6000, -1),
                    new(12, 6000, -2000), new(12, -6000, -2000)], System.Numerics.Vector3.UnitX,
                    edgeOnWall: cutWall, edgeOnCutWall: cutWall);
            ambient.AddOccluder([new(40, -20000, casterDepth), new(20000, -20000, casterDepth),
                new(20000, 20000, casterDepth), new(40, 20000, casterDepth)], System.Numerics.Vector3.UnitZ);
            var tones = ambient.Calculate(cutDepth: -6000);
            return tones is { Count: > 0 } ? tones[polygon].Image.Rgb[12] : (byte)255;
        }
    }

    [Theory]
    [InlineData(true, true, -5000, true)]
    [InlineData(true, true, -6500, false)]
    [InlineData(true, false, -5000, false)]
    [InlineData(false, true, -5000, false)]
    public void AmbientOcclusion_SamplesTerrainUpToTheSectionPlaneIndependentlyOfModelFaces(
        bool sampleTerrain, bool isTerrain, float terrainDepth, bool shaded)
    {
        var ambient = new ElevationPrinter.AmbientOcclusion(0.5, (0, 0, 10, 10), binaryVisibility: true);
        ambient.AddReceiver([(0, 0), (10, 0), (10, 10), (0, 10)], null,
            System.Numerics.Vector3.Zero, -System.Numerics.Vector3.UnitZ, sampleTerrainToSectionPlane: sampleTerrain);
        AddPlane(-2000, terrain: false);
        AddPlane(terrainDepth, isTerrain);

        var tones = ambient.Calculate(cutDepth: -6000);

        if (shaded)
            Assert.All(Assert.Single(tones!).Value.Image.Rgb, sample => Assert.InRange(sample, (byte)188, (byte)254));
        else
            Assert.Null(tones);

        void AddPlane(float depth, bool terrain) =>
            ambient.AddOccluder([new(-20000, -20000, depth), new(20000, -20000, depth),
                new(20000, 20000, depth), new(-20000, 20000, depth)], System.Numerics.Vector3.UnitZ, terrain: terrain);
    }

    [Theory]
    [InlineData(true, -300, true)]
    [InlineData(false, -300, false)]
    [InlineData(true, -2200, false)]
    public void AmbientOcclusion_TerrainOnlyFinishUsesItsBaseToneAndTheSectionLimit(
        bool terrain, float depth, bool shaded)
    {
        var ambient = new ElevationPrinter.AmbientOcclusion(0.5, (0, 0, 10, 10), binaryVisibility: true);
        ambient.AddReceiver([(0, 0), (10, 0), (10, 10), (0, 10)], null,
            System.Numerics.Vector3.Zero, -System.Numerics.Vector3.UnitZ,
            gray: 0.8, sampleTerrainToSectionPlane: true, binaryTerrainVisibility: true, terrainLightingOnly: true);
        AddPlane(-50, terrain: false);
        AddPlane(depth, terrain);

        var tones = ambient.Calculate(cutDepth: -2000);
        if (shaded)
            Assert.All(Assert.Single(tones!).Value.Image.Rgb, sample => Assert.InRange(sample, (byte)145, (byte)155));
        else
            Assert.Null(tones);

        void AddPlane(float offset, bool terrain) =>
            ambient.AddOccluder([new(-20000, -20000, offset), new(20000, -20000, offset),
                new(20000, 20000, offset), new(-20000, 20000, offset)],
                System.Numerics.Vector3.UnitZ, terrain: terrain);
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    public void AmbientOcclusion_SkipsOnlyTheAttachedRoof(bool attached, bool separateRoof, bool shaded)
    {
        var ambient = new ElevationPrinter.AmbientOcclusion(0.5, (0, 0, 10, 10), binaryVisibility: true);
        ambient.AddReceiver([(0, 0), (10, 0), (10, 10), (0, 10)], null,
            System.Numerics.Vector3.Zero, -System.Numerics.Vector3.UnitZ, attachedRoofIds: attached ? [1] : null);
        AddRoof(1, -100);
        if (separateRoof) AddRoof(2, -200);

        Assert.Equal(shaded, ambient.Calculate() is { Count: 1 });

        void AddRoof(int roofId, float depth) =>
            ambient.AddOccluder([new(-10000, -10000, depth), new(10000, -10000, depth),
                new(10000, 10000, depth), new(-10000, 10000, depth)], System.Numerics.Vector3.UnitZ, roofId: roofId);
    }

    [Fact]
    public void AmbientOcclusion_ModulatesTheSavedSurfaceTone()
    {
        var ambient = new ElevationPrinter.AmbientOcclusion(0.5, (0, 0, 10, 10), binaryVisibility: true);
        ambient.AddReceiver([(0, 0), (10, 0), (10, 10), (0, 10)], null,
            System.Numerics.Vector3.Zero, -System.Numerics.Vector3.UnitZ, gray: 0.6);
        ambient.AddOccluder([new(-10000, -10000, -25), new(10000, -10000, -25),
            new(10000, 10000, -25), new(-10000, 10000, -25)], System.Numerics.Vector3.UnitZ);

        var patch = Assert.Single(ambient.Calculate()!).Value;
        Assert.All(patch.Image.Rgb, sample => Assert.Equal(111, sample));
    }

    [Fact]
    public void AmbientOcclusion_UsesTheGlassResponseOnlyForTerrainLitWindowPanes()
    {
        var crop = (-600d, 0d, 600d, 1600d);
        var ambient = new ElevationPrinter.AmbientOcclusion(0.8, crop, terrainProjectionOnly: true);
        List<(double X, double Y)> window = [(-500, 500), (500, 500), (500, 1500), (-500, 1500)];
        var wall = window.ToList();
        var center = new System.Numerics.Vector3(0, 0, 2500);
        var normal = -System.Numerics.Vector3.UnitZ;
        ambient.AddReceiver(window, null, center, normal, gray: 253 / 255d, sampleTerrainToSectionPlane: true);
        ambient.AddReceiver(wall, null, center, normal, gray: 253 / 255d, sampleTerrainToSectionPlane: true);
        Assert.Null(ambient.Calculate(windowGlass: new HashSet<List<(double X, double Y)>> { window }));

        ambient.AddOccluder([new(-10000, 0, 0), new(10000, 0, 0),
            new(10000, 0, 10000), new(-10000, 0, 10000)], System.Numerics.Vector3.UnitY, terrain: true);
        var original = ambient.Calculate()!;
        var shaded = ambient.Calculate(windowGlass: new HashSet<List<(double X, double Y)>> { window })!;

        Assert.Equal(original[wall].Image.Rgb, shaded[wall].Image.Rgb);
        var glassPixels = shaded[window].Image.Rgb;
        Assert.All(glassPixels, sample => Assert.Equal(0, (253 - sample) % 2));
        Assert.True(glassPixels.Average(sample => sample) > original[window].Image.Rgb.Average(sample => sample));
        Assert.Contains(glassPixels, sample => sample < 253);
    }

    [Fact]
    public void AmbientOcclusion_OrientsDirectLightOnWallsOutsideNearerGlazing()
    {
        var ambient = new ElevationPrinter.AmbientOcclusion(0.5, (0, 0, 10, 10));
        var normal = new System.Numerics.Vector3(0.8f, 0, -0.6f);
        List<(double X, double Y)> wall = [(0, 0), (10, 0), (10, 10), (0, 10)];
        ambient.AddReceiver(wall, null, System.Numerics.Vector3.Zero, normal, orientDirectLight: true);
        ambient.AddOccluder([new(0, 0, 0), new(10, 0, 40f / 3), new(10, 10, 40f / 3), new(0, 10, 0)], normal);
        List<(double X, double Y)> nearPane = [(5, 0), (9, 0), (9, 10), (5, 10)];
        ambient.AddGlazing(nearPane, null, -10);
        ambient.AddGlazing(nearPane, null, 30);
        ambient.AddGlazing(nearPane, null, 8);
        ambient.AddGlazing([(11, 0), (20, 0), (20, 10), (11, 10)], null, -10);

        var patch = Assert.Single(ambient.Calculate()!).Value;

        Assert.All(patch.Image.Rgb, sample => Assert.Equal(231, sample));
        Assert.All(patch.ThroughGlass!.Rgb, sample => Assert.Equal(255, sample));
        Assert.Equal(2, patch.Glass!.Count);
        Assert.Equal(nearPane, patch.Glass![0].Polygon);
        Assert.Equal(6.0075, patch.Glass[1].Polygon.Min(point => point.X), 4);
        Assert.Equal(9, patch.Glass[1].Polygon.Max(point => point.X), 6);
    }

    [Fact]
    public void AmbientOcclusion_SamplesCoveredPartsOfAPartlyVisibleFace()
    {
        var ambient = new ElevationPrinter.AmbientOcclusion(0.5, (0, 0, 10, 10));
        ambient.AddReceiver([(0, 0), (10, 0), (10, 10), (0, 10)], null,
            System.Numerics.Vector3.Zero, -System.Numerics.Vector3.UnitZ);
        ambient.AddOccluder([new(-100, -100, -1), new(4, -100, -1), new(4, 100, -1), new(-100, 100, -1)],
            System.Numerics.Vector3.UnitZ);

        var patch = Assert.Single(ambient.Calculate()!).Value.Image;

        Assert.True(patch.Rgb[0] < byte.MaxValue);
    }

    [Theory]
    [InlineData(true, 199)]
    [InlineData(true, 201)]
    [InlineData(false, 199)]
    public void AmbientOcclusion_UsesVisibleSlabSamplesAtNearerCutCaps(bool exclude, double capDepth)
    {
        var normal = System.Numerics.Vector3.UnitZ;
        var ambient = new ElevationPrinter.AmbientOcclusion(0.5, (0, 0, 300, 300));
        ambient.AddReceiver([(0, 0), (300, 0), (300, 300), (0, 300)], null, new(0, 0, 200), -normal,
            excludeSamplesBehindCut: exclude);
        ambient.AddOccluder([new(200, -1000, 199), new(1000, -1000, 199), new(1000, 1000, 199),
            new(200, 1000, 199)], normal);
        ambient.AddOccluder([new(-1500, -1500, -700), new(1500, -1500, -700), new(1500, 1500, -700),
            new(-1500, 1500, -700)], normal);
        List<List<(double X, double Y)>> caps = [[(200, -20), (310, -20), (310, 320), (200, 320)]];

        var baseline = Assert.Single(ambient.Calculate()!).Value.Image.Rgb;
        var result = Assert.Single(ambient.Calculate(caps, capDepth)!).Value.Image.Rgb;

        if (exclude && capDepth < 200)
        {
            Assert.True(baseline[6] < baseline[3]);
            Assert.Equal(baseline[0], result[0]);
            Assert.Equal(baseline[3], result[3]);
            Assert.Equal(baseline[3], result[6]);
        }
        else
            Assert.Equal(baseline, result);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AmbientOcclusion_SamplesNarrowFramesBesideAnOpening(bool enclosed)
    {
        var ambient = new ElevationPrinter.AmbientOcclusion(0.5, (0, 0, 10, 10));
        List<(double X, double Y)> receiver = enclosed
            ? [(0, 0), (10, 0), (10, 10), (0, 10)]
            : [(0, 0), (1, 0), (1, 9), (9, 9), (9, 0), (10, 0), (10, 10), (0, 10)];
        ambient.AddReceiver(receiver, enclosed ? [[(1, 1), (9, 1), (9, 9), (1, 9)]] : null,
            System.Numerics.Vector3.Zero, -System.Numerics.Vector3.UnitZ);
        ambient.AddOccluder([new(-100, -100, -0.1f), new(4, -100, -0.1f),
            new(4, 100, -0.1f), new(-100, 100, -0.1f)], System.Numerics.Vector3.UnitZ);

        var patch = Assert.Single(ambient.Calculate()!).Value.Image;

        Assert.InRange(patch.Rgb[0], 187, 190);
        Assert.Equal(byte.MaxValue, patch.Rgb[6]);
    }

    [Theory]
    [InlineData(20, true)]
    [InlineData(2000, false)]
    public void AmbientOcclusion_UsesNearbyPhysicalBlockers(float distance, bool shaded)
    {
        var ambient = new ElevationPrinter.AmbientOcclusion(0.5, (0, 0, 10, 10));
        List<(double X, double Y)> receiver = [(0, 0), (10, 0), (10, 10), (0, 10)];
        ambient.AddReceiver(receiver, null, System.Numerics.Vector3.Zero, -System.Numerics.Vector3.UnitZ);
        ambient.AddOccluder([new(distance, -5000, -5000), new(distance, 5000, -5000),
            new(distance, 5000, 0), new(distance, -5000, 0)], System.Numerics.Vector3.UnitX);

        var tones = ambient.Calculate();
        if (shaded) Assert.InRange(Assert.Single(tones!).Value.Image.Rgb.Min(), 188, 254);
        else Assert.Null(tones);
    }

    [Theory]
    [InlineData(false, false, false, true)]
    [InlineData(false, false, true, true)]
    [InlineData(true, false, false, true)]
    [InlineData(true, false, true, false)]
    [InlineData(false, true, false, true)]
    [InlineData(false, true, true, false)]
    public void AmbientOcclusion_ExcludesProjectedFloorAndEdgeOnWallHitsForProjectedFinishShadows(
        bool projectedFloor, bool edgeOnWall, bool projectedFinishShadows, bool shaded)
    {
        var ambient = new ElevationPrinter.AmbientOcclusion(0.5, (0, 0, 10, 10));
        List<(double X, double Y)> receiver = [(0, 0), (10, 0), (10, 10), (0, 10)];
        ambient.AddReceiver(receiver, null, System.Numerics.Vector3.Zero, -System.Numerics.Vector3.UnitZ,
            projectedFinishShadows: projectedFinishShadows);
        ambient.AddOccluder([new(20, -5000, -5000), new(20, 5000, -5000),
            new(20, 5000, 0), new(20, -5000, 0)], System.Numerics.Vector3.UnitX,
            projectedFloor: projectedFloor, edgeOnWall: edgeOnWall);

        var tones = ambient.Calculate();

        if (shaded) Assert.InRange(Assert.Single(tones!).Value.Image.Rgb.Min(), 188, 254);
        else Assert.Null(tones);
    }

    [Fact]
    public void DrawContent_InksCoincidentCroppedSiteEdgesOnce()
    {
        var edge = new ElevationPrinter.CollectedEdge(-100, 0, 1100, 0, 0, 0, -1, -1, 0, 0, 0, 0,
            false, (int)BuiltInCategory.OST_Entourage);
        var content = new ElevationPrinter.ElevationContent([], [], [], [], [], 0, 0, 1000, 1000,
            SiteOutlines: [edge, edge with { X1 = 1200, X2 = -200 }, edge with { Y2 = 500 }]);
        var page = new PdfDocument().AddPage(PdfPageSize.A1.Landscape);

        ElevationPrinter.DrawContent(page, content, 100, 10, 10, clipRect: (0, 0, 1000, 1000));

        Assert.Equal(2, CountOccurrences(page.Content, " l S\n"));
    }

    [Fact]
    public void BlendPlantPanels_SoftensTheJointWithinTheVisibleTree()
    {
        var panels = new Dictionary<byte, List<List<(double X, double Y)>>>
        {
            [200] = [[(0, 0), (360, 0), (360, 360), (0, 360)]],
            [240] = [[(360, 0), (720, 0), (720, 360), (360, 360)]],
        };
        var blend = ElevationPrinter.ScreenSpaceShadows.BlendPlantPanels((0, 0, 720, 360), 100, panels, null);
        Assert.NotNull(blend);
        var image = blend.Tone.Image;
        int row = image.Height / 2;
        byte Pixel(int col) => image.Rgb[(row * image.Width + col) * 3];
        Assert.Equal(255, Pixel(0));
        Assert.Equal(255, Pixel(image.Width - 1));
        Assert.InRange(Pixel(image.Width / 2 - 1), (byte)205, (byte)219);
        Assert.InRange(Pixel(image.Width / 2), (byte)221, (byte)235);

        panels[240] = [[(540, 0), (720, 0), (720, 360), (540, 360)]];
        Assert.Null(ElevationPrinter.ScreenSpaceShadows.BlendPlantPanels((0, 0, 720, 360), 100, panels, null));
    }

    [Fact]
    public void PlantTerrainTones_ShadeNearbyPlantingThroughTheCropButRespectTerrainOpenings()
    {
        List<(double X, double Y)> terrain = [(-40000, -40000), (40000, -40000), (40000, 0), (-40000, 0)];
        List<(double X, double Y)> opening = [(-20000, -20000), (20000, -20000), (20000, 0), (-20000, 0)];
        List<(double X, double Y)> plant = [(-1000, 1000), (1000, 1000), (1000, 18500), (-1000, 18500)];
        var plants = new Dictionary<byte, List<List<(double X, double Y)>>> { [231] = [plant] };
        var crop = (-1000d, 1000d, 1000d, 18500d);

        var tones = ElevationPrinter.ScreenSpaceShadows.PlantTerrainTones(crop, [(terrain, null), (terrain, null)], plants);

        var patch = Assert.Single(tones!).Value;
        var image = patch.Image;
        int stride = image.Width * 3;
        Assert.All(image.Rgb[..stride], gray => Assert.Equal(231, gray));
        Assert.All(image.Rgb[^stride..], gray => Assert.InRange(gray, (byte)156, (byte)160));
        int middle = image.Height / 2 * stride;
        Assert.All(image.Rgb[middle..(middle + stride)], gray => Assert.InRange(gray, (byte)210, (byte)216));
        double step = (patch.Y1 - patch.Y0) / image.Height;
        int penumbraRow = image.Height - 1 - (int)((11700 - patch.Y0) / step);
        int penumbra = penumbraRow * stride;
        Assert.All(image.Rgb[penumbra..(penumbra + stride)], gray => Assert.InRange(gray, (byte)224, (byte)229));
        var sparseCrop = (-1000d, 12000d, 1000d, 18500d);
        Assert.Null(ElevationPrinter.ScreenSpaceShadows.PlantTerrainTones(sparseCrop, [(terrain, null)], plants));
        Assert.Null(ElevationPrinter.ScreenSpaceShadows.PlantTerrainTones(crop, [(terrain, [opening])], plants));
    }

    [Fact]
    public void PaneScreenShadows_UseVisiblePaneDepthAndRespectOpeningsAndScale()
    {
        List<(double X, double Y)> wall = [(1200, 0), (3300, 0), (3300, 1600), (1200, 1600)];
        List<(double X, double Y)> pane = [(100, 0), (1050, 0), (1050, 1500), (100, 1500)];
        List<(double X, double Y)> hole = [(1450, 700), (1800, 700), (1800, 950), (1450, 950)];
        List<(List<(double X, double Y)> Points, double Depth, bool Outline)> faces =
            [(wall, 6500, true), (pane, 100, true), (pane, 125, true)];
        var openings = new Dictionary<List<(double X, double Y)>, List<List<(double X, double Y)>>>
        {
            [wall] = [hole],
        };
        var receivers = new Dictionary<List<(double X, double Y)>, double> { [wall] = 6500 };
        var crop = (0d, 0d, 3300d, 1600d);
        var fullScale = new ElevationPrinter.ScreenSpaceShadows(crop, 20, 0.5)
            .Calculate(faces, [1, 2, 2], openings, [2], receivers, null)![wall];
        var halfScale = new ElevationPrinter.ScreenSpaceShadows(crop, 40, 0.5)
            .Calculate(faces, [1, 2, 2], openings, [2], receivers, null)![wall];
        var finish = new ElevationPrinter.ScreenSpaceShadows(crop, 20, 0.5)
            .Calculate(faces, [1, 2, 2], openings, [2], receivers, null,
                baseFills: new Dictionary<List<(double X, double Y)>, double?> { [wall] = 253 / 255d })![wall];

        Assert.True(fullScale.Image.TransparentWhite);
        byte near = ShadeAt(fullScale, 1325, 800);
        Assert.True(near < 255);
        Assert.True(ShadeAt(halfScale, 1325, 800) > near);
        Assert.True(ShadeAt(finish, 1325, 800) < near);
        Assert.Equal(255, ShadeAt(fullScale, 1550, 820));

        faces.Add((pane, 0, true));
        Assert.Null(new ElevationPrinter.ScreenSpaceShadows(crop, 20, 0.5)
            .Calculate(faces, [1, 2, 2, 3], openings, [2], receivers, null));

        static byte ShadeAt(ElevationPrinter.AmbientPatch patch, double x, double y)
        {
            int column = (int)((x - patch.X0) / (patch.X1 - patch.X0) * patch.Image.Width);
            int row = (int)((patch.Y1 - y) / (patch.Y1 - patch.Y0) * patch.Image.Height);
            return patch.Image.Rgb[(row * patch.Image.Width + column) * 3];
        }
    }

    [Fact]
    public void ScreenShadows_AppliesModelShadowsBeforeSectionOpeningAttenuation()
    {
        List<(double X, double Y)> wall = [(1200, 0), (3300, 0), (3300, 1600), (1200, 1600)];
        List<(double X, double Y)> caster = [(100, 0), (1050, 0), (1050, 1500), (100, 1500)];
        List<(List<(double X, double Y)> Points, double Depth, bool Outline)> faces =
            [(wall, 6500, true), (caster, 3500, true)];
        var openings = new Dictionary<List<(double X, double Y)>, List<List<(double X, double Y)>>>();
        var receivers = new Dictionary<List<(double X, double Y)>, double> { [wall] = 6500 };
        var baseFills = new Dictionary<List<(double X, double Y)>, double?> { [wall] = 249 / 255d };
        var tone = new ElevationPrinter.AmbientPatch(new PdfRasterImage(1, 1, [218, 218, 218]), 1200, 0, 3300, 1600);
        var local = new Dictionary<List<(double X, double Y)>, ElevationPrinter.AmbientPatch> { [wall] = tone };
        var shadows = new ElevationPrinter.ScreenSpaceShadows((0, 0, 3300, 1600), 20, 0.5);
        var limitedByOpening = shadows.Calculate(faces, [1, 2], openings, [2], receivers, local, baseFills: baseFills)![wall];
        local[wall] = tone with { BeforeSectionOpening = new PdfRasterImage(1, 1, [237, 237, 237]) };
        var combined = shadows.Calculate(faces, [1, 2], openings, [2], receivers, local, baseFills: baseFills)![wall];

        Assert.True(combined.Image.Rgb.Min() < limitedByOpening.Image.Rgb.Min());
        Assert.Null(shadows.Calculate([faces[0]], [1], openings, [2], receivers, local, baseFills: baseFills));
    }

    [Fact]
    public void ScreenShadows_UsesLocalDepthForObliqueReceiversAndCasters()
    {
        List<(double X, double Y)> wall = [(1200, 0), (3300, 0), (3300, 1600), (1200, 1600)];
        List<(double X, double Y)> caster = [(-2000, -1000), (1050, -1000), (1050, 2600), (-2000, 2600)];
        List<(double X, double Y)> cover = [.. caster];
        List<(List<(double X, double Y)> Points, double Depth, bool Outline)> faces =
            [(wall, 6250, true), (caster, 5100, true), (cover, 4500, true)];
        var openings = new Dictionary<List<(double X, double Y)>, List<List<(double X, double Y)>>>();
        var receivers = new Dictionary<List<(double X, double Y)>, double> { [wall] = 6250 };
        var shadows = new ElevationPrinter.ScreenSpaceShadows((-2000, -1000, 3300, 2600), 20, 0.5);
        ElevationPrinter.FaceDepth?[] planes =
            [new(1, 0, 4000, 5200, 7300), new(-4, 0, 3200, -1000, 11200), null];

        Assert.Null(shadows.Calculate(faces, [1, 2, 3], openings, [2], receivers, null));

        var tone = Assert.Single(shadows.Calculate(faces, [1, 2, 3], openings, [2], receivers, null,
            faceDepths: planes)!).Value;
        Assert.Contains(tone.Image.Rgb, gray => gray < 255);
    }

    [Theory]
    [InlineData(false, "0.72 0.72 0.72 rg", false, false)]
    [InlineData(false, "0.72 0.72 0.72 rg", true, false)]
    [InlineData(false, "0.72 0.72 0.72 rg", true, true)]
    [InlineData(true, "0.9 g\n", false, false)]
    public void DrawContent_UsesThePaneToneForTheSectionKind(bool detailCallout, string fillOperator, bool ambientPatch,
        bool coversBacking)
    {
        var glass = new Element { Id = 1, HasShadingAppearance = true, SerializedMaterialTransparency = 0.9 };
        var wall = new Element { Id = 2, HasShadingAppearance = true };
        Add(glass, BuiltInParameter.MATERIAL_PARAM_COLOR, StorageType.Integer, 0);
        Add(wall, BuiltInParameter.MATERIAL_PARAM_COLOR, StorageType.Integer, 0xffffff);
        var document = Document(glass, wall);
        var glazing = new ElevationPrinter.AmbientGlazing(0.8, detailCallout);
        List<(double X, double Y)> back = [(0, 0), (500, 0), (500, 1000), (0, 1000)];
        List<(double X, double Y)> pane = [(200, 200), (800, 200), (800, 800), (200, 800)];
        List<(double X, double Y)> front = [(150, 400), (850, 400), (850, 500), (150, 500)];
        glazing.Add(document, back, 240, 240, wall.Id, glazing: false);
        glazing.Add(document, pane, 100, 100, glass.Id, glazing: true, coversBacking: coversBacking);
        glazing.Add(document, front, 50, 50, wall.Id, glazing: false);
        var tones = ambientPatch
            ? new Dictionary<List<(double X, double Y)>, ElevationPrinter.AmbientPatch>
            {
                [pane] = new(new PdfRasterImage(1, 1, [150, 150, 150]), 200, 200, 800, 800),
            }
            : null;
        var content = new ElevationPrinter.ElevationContent([(back, 240, false), (pane, 100, false), (front, 50, false)],
            [], [], [], [], 0, 0, 1000, 1000, Glazing: glazing, AmbientTones: tones);
        var page = new PdfDocument().AddPage(PdfPageSize.A1.Landscape);
        ElevationPrinter.DrawContent(page, content, 50, 10, 10);

        Assert.Equal(coversBacking ? 0 : 1, CountOccurrences(page.Content, fillOperator));
        Assert.Equal(ambientPatch, page.Content.Contains("/Im", StringComparison.Ordinal));
        if (!detailCallout)
        {
            int backdrop = page.Content.IndexOf(coversBacking ? "0.576 g\n" : "0.72 g\n", StringComparison.Ordinal);
            int clip = page.Content.IndexOf("W* n", StringComparison.Ordinal);
            Assert.True(backdrop >= 0 && backdrop < clip);
            if (ambientPatch && !coversBacking)
            {
                int image = page.Content.IndexOf("/Im", StringComparison.Ordinal);
                int backing = page.Content.IndexOf(fillOperator, StringComparison.Ordinal);
                Assert.True(clip < image && image < backing);
            }
        }
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, true)]
    public void DrawContent_BatchesAdjacentFurnitureShadesWithoutReorderingOverlappingFaces(
        bool overlaps, bool cropped, bool batched)
    {
        List<(double X, double Y)> left = [(0, 0), (200, 0), (200, 200), (0, 200)];
        List<(double X, double Y)> right = [(200, 0), (400, 0), (400, 200), (200, 200)];
        double leftOfInterveningFace = overlaps ? 175 : 425;
        List<(double X, double Y)> intervening =
            [(leftOfInterveningFace, 0), (450, 0), (450, 200), (leftOfInterveningFace, 200)];
        var cylinder = new ElevationPrinter.SmoothSurface(1, 2, 0, 200, 0, 0, 0, 0, 0, 1);
        var surfaces = new Dictionary<List<(double X, double Y)>, ElevationPrinter.SmoothSurface>
            { [left] = cylinder, [right] = cylinder };
        double firstShadeX = cropped ? 25 : 0;
        var tones = new Dictionary<List<(double X, double Y)>, ElevationPrinter.AmbientPatch>
        {
            [left] = new(new PdfRasterImage(1, 1, [180, 180, 180]), firstShadeX, 0, 200, 200),
            [right] = new(new PdfRasterImage(1, 1, [210, 210, 210]), 200, 0, 400, 200),
        };
        var content = new ElevationPrinter.ElevationContent(
            [(left, 60, false), (intervening, 50, false), (right, 40, false)],
            [], [], [], [], 0, 0, 450, 200, AmbientTones: tones, FurnitureAmbientSurfaces: surfaces);
        var page = new PdfDocument().AddPage(PdfPageSize.A1.Landscape);

        ElevationPrinter.DrawContent(page, content, 20, 10, 10,
            clipRect: cropped ? (25, 0, 450, 200) : null);

        Assert.Equal(batched ? 1 : 2, page.Images.Count);
        if (batched)
        {
            var image = Assert.IsType<PdfRasterImage>(Assert.Single(page.Images));
            Assert.Equal((byte)180, image.Rgb[0]);
            Assert.Equal((byte)210, image.Rgb[^1]);
        }
    }

    [Theory]
    [InlineData(BuiltInCategory.OST_CurtainWallPanels, true, 0.9, true)]
    [InlineData(BuiltInCategory.OST_CurtainWallPanels, false, 0.9, false)]
    [InlineData(BuiltInCategory.OST_CurtainWallPanels, true, 0.0, false)]
    [InlineData(BuiltInCategory.OST_Mass, true, 0.9, true)]
    [InlineData(BuiltInCategory.OST_Mass, true, 0.0, false)]
    [InlineData(BuiltInCategory.OST_MassForm, true, 0.9, true)]
    public void DrawContent_CompositesASavedTransparentDetailSurfaceOnce(
        BuiltInCategory category, bool ambient, double transparency, bool expected)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        var material = new Element
        {
            Id = 901, HasShadingAppearance = true, SerializedMaterialTransparency = transparency,
        };
        Add(material, BuiltInParameter.MATERIAL_PARAM_COLOR, StorageType.Integer, 0);
        var pane = QuadWall(902, [[8, 0, 0], [8, 4, 0], [8, 4, 4], [8, 0, 4]],
            [1, 0, 0], (int)category);
        var back = QuadWall(903, [[7.9, 0, 0], [7.9, 0, 4], [7.9, 4, 4], [7.9, 4, 0]], [-1, 0, 0]);
        foreach (var face in pane.Geometry!.Faces.Concat(back.Geometry!.Faces))
        {
            face.PlaneSurface = true;
            if (category == BuiltInCategory.OST_MassForm)
                face.NestedRenderStyleId = material.Id;
            else
                face.RenderStyleId = material.Id;
        }
        pane.Geometry.Faces.Add(back.Geometry.Faces[0]);
        var document = Document(view, material, pane, WallWithFace(904));
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        if (ambient) document.RawData.ViewAmbientFractions = new Dictionary<int, double> { [view.Id] = 0.5 };
        var crop = (-100d, -100d, 1300d, 1300d);
        var content = ElevationPrinter.Collect(document, "section", planeView: view,
            isDetail: true, cropWindow: crop)!;
        var pdf = new PdfDocument();
        var page = pdf.AddPage(PdfPageSize.A1.Landscape);

        ElevationPrinter.DrawContent(page, content, 20, 10, 10, 0.82, document, crop);
        string commands = PdfTestContent.Read(pdf);

        if (expected)
        {
            Assert.Equal(2, content.DetailGlass!.Count);
            Assert.Single(content.DetailGlass.Values, value => value.Opacity == 0);
            Assert.Equal(1, CountOccurrences(page.Content, "q /Gs0 gs\n"));
            Assert.Contains("/Gs0 << /Type /ExtGState /ca 0.1 >>", commands);
        }
        else
        {
            Assert.Null(content.DetailGlass);
            Assert.DoesNotContain("/ExtGState", commands);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DrawContent_PaintsOpaquePaneAmbientShadeUnderItsModelPattern(bool opaque)
    {
        List<(double X, double Y)> pane = [(0, 0), (200, 0), (200, 300), (0, 300)];
        var shade = new PdfRasterImage(1, 1, [225, 225, 225]);
        var panes = new Dictionary<List<(double X, double Y)>, (double Gray, double Opacity)>
            { [pane] = (240 / 255d, opaque ? 1 : 0.1) };
        var tones = new Dictionary<List<(double X, double Y)>, ElevationPrinter.AmbientPatch>
            { [pane] = new(shade, 0, 0, 200, 300) };
        var hatches = new Dictionary<List<(double X, double Y)>, ElevationPrinter.ModelHatch>
            { [pane] = new([], []) };
        var content = new ElevationPrinter.ElevationContent(
            [(pane, 10, false)], [], [], [], [], 0, 0, 200, 300,
            DetailGlass: panes, AmbientTones: tones, ModelHatches: hatches);
        var page = new PdfDocument().AddPage(PdfPageSize.A1.Landscape);

        ElevationPrinter.DrawContent(page, content, 20, 10, 10);

        Assert.Equal(opaque, page.Images.Any(image => ReferenceEquals(image, shade)));
    }

    [Theory]
    [InlineData(0, 50, 0.5)]
    [InlineData(21, 50, 1.0)]
    [InlineData(22, 0, 0.78)]
    [InlineData(100, 50, 0.0)]
    public void Collect_UsesSavedCurtainPaneTransparencyInHiddenLineDetails(
        int elementTransparency, int categoryTransparency, double opacity)
    {
        const int category = (int)BuiltInCategory.OST_CurtainWallPanels;
        var view = SectionView(900, [10, 0, 0]);
        view.SectionViewerId = 903;
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        var material = new Element
        {
            Id = 901, HasShadingAppearance = true, SerializedMaterialTransparency = 0.9,
        };
        Add(material, BuiltInParameter.MATERIAL_PARAM_COLOR, StorageType.Integer, 0);
        var pane = QuadWall(902, [[8, 0, 0], [8, 4, 0], [8, 4, 4], [8, 0, 4]], [1, 0, 0], category);
        var face = Assert.Single(pane.Geometry!.Faces);
        face.RenderStyleId = material.Id;
        face.PlaneSurface = true;
        view.SectionDisplay = new ViewModelDisplay(2, true, true, 0)
        {
            ElementTransparency = new Dictionary<int, int> { [pane.Id] = elementTransparency },
            CategoryTransparency = new Dictionary<int, int> { [category] = categoryTransparency },
        };
        var document = Document(view, pane, material);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        document.RawData.SectionViews = new Dictionary<int, (int, double, IReadOnlyList<double[]>?)>
            { [903] = (904, 20, null) };
        document.RawData.DetailSectionViews = new HashSet<int> { view.Id };
        document.RawData.ViewAmbientFractions = new Dictionary<int, double> { [view.Id] = 0.5 };

        var content = ElevationPrinter.Collect(document, "section", planeView: view, isDetail: true,
            cropWindow: (-100, -100, 1300, 1300))!;

        var (_, paneStyle) = Assert.Single(content.DetailGlass!);
        Assert.Equal(253 / 255d, paneStyle.Gray);
        Assert.Equal(opacity, paneStyle.Opacity, precision: 6);
    }

    [Theory]
    [InlineData(0, 50, 0.50)]
    [InlineData(21, 50, 0.79)]
    [InlineData(22, 0, 0.78)]
    [InlineData(100, 50, 0.00)]
    public void Collect_UsesSavedCurtainPaneTransparencyInRegularSections(
        int elementTransparency, int categoryTransparency, double opacity)
    {
        const int category = (int)BuiltInCategory.OST_CurtainWallPanels;
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 50);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -2, -2, 6, 6, true);
        var material = new Element { Id = 901, HasShadingAppearance = true, SerializedMaterialTransparency = 0.9 };
        Add(material, BuiltInParameter.MATERIAL_PARAM_COLOR, StorageType.Integer, 0);
        var pane = QuadWall(902, [[8, 0, 0], [8, 4, 0], [8, 4, 4], [8, 0, 4]], [1, 0, 0], category);
        var glass = Assert.Single(pane.Geometry!.Faces);
        glass.RenderStyleId = material.Id;
        glass.PlaneSurface = true;
        glass.ModelPattern = new(906, [0, 0, 0], [0, 1, 0], [0, 0, 1]);
        var backing = QuadWall(903, [[7, 1, 1], [7, 3, 1], [7, 3, 3], [7, 1, 3]], [1, 0, 0]);
        Assert.Single(backing.Geometry!.Faces).PlaneSurface = true;
        view.SectionDisplay = new ViewModelDisplay(2, true, true, 0)
        {
            ElementTransparency = new Dictionary<int, int> { [pane.Id] = elementTransparency },
            CategoryTransparency = new Dictionary<int, int> { [category] = categoryTransparency },
        };
        var document = Document(view, material, pane, backing);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        document.RawData.OpaqueViewsWithSurfacePatterns = new HashSet<int> { view.Id };
        document.RawData.MaterialPatterns = new Dictionary<int, (int, int, int?)> { [material.Id] = (-1, 906, 0) };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;
        var (_, paneStyle) = Assert.Single(content.DetailGlass!);
        Assert.Equal(253 / 255d, paneStyle.Gray);
        Assert.Equal(opacity, paneStyle.Opacity, precision: 6);
        var backingEdges = content.Edges.Where(edge => edge.CategoryId == backing.CategoryId);
        Assert.NotEmpty(backingEdges);
        Assert.All(backingEdges, edge => Assert.Equal(1 - opacity, edge.PaneTransmission, precision: 6));
        Assert.Contains(content.Edges, edge => edge.CategoryId == pane.CategoryId && edge.PaneTransmission == 1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DrawContent_ShadesACurtainPaneUnderItsPatternFromADeckOutsideTheCrop(bool detailPath)
    {
        const int category = (int)BuiltInCategory.OST_CurtainWallPanels;
        var view = SectionView(900, [40, 0, 0]);
        view.SectionViewerId = 903;
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        var material = new Element { Id = 901, HasShadingAppearance = true, SerializedMaterialTransparency = 0.9 };
        Add(material, BuiltInParameter.MATERIAL_PARAM_COLOR, StorageType.Integer, 0);
        var pane = QuadWall(902, [[0, 0, 0], [0, 4, 0], [0, 4, 4], [0, 0, 4]], [1, 0, 0], category);
        var paneFace = Assert.Single(pane.Geometry!.Faces);
        paneFace.PlaneSurface = true;
        paneFace.RenderStyleId = material.Id;
        var deck = QuadWall(905, [[20, -10, 1], [20, -1, 1], [20, -1, 3], [20, -10, 3]], [1, 0, 0],
            (int)BuiltInCategory.OST_Floors);
        Assert.Single(deck.Geometry!.Faces).PlaneSurface = true;
        var document = Document(view, material, pane, deck);
        document.RawData.SectionViews = new Dictionary<int, (int, double, IReadOnlyList<double[]>?)>
            { [903] = (904, 20, null) };
        document.RawData.DetailSectionViews = new HashSet<int> { view.Id };
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        document.RawData.ViewAmbientFractions = new Dictionary<int, double> { [view.Id] = 0.5 };
        var crop = (-10d, -10d, 1300d, 1300d);
        view.ViewCrop = new ViewCropFrame(40, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0],
            -10 / FeetToMillimetres, -10 / FeetToMillimetres, 1300 / FeetToMillimetres, 1300 / FeetToMillimetres, true);
        document.RawData.OpaqueViewsWithSurfacePatterns = new HashSet<int> { view.Id };
        document.RawData.ViewAmbientLight = new Dictionary<int, double> { [view.Id] = 0.8 };
        document.RawData.MaterialPatterns = new Dictionary<int, (int, int, int?)> { [material.Id] = (-1, 906, 0) };
        paneFace.ModelPattern = new(906, [0, 0, 0], [0, 1, 0], [0, 0, 1]);

        var content = ElevationPrinter.Collect(document, "section", planeView: view,
            isDetail: detailPath, cropWindow: detailPath ? crop : null)!;

        var points = Assert.Single(content.DetailGlass!).Key;
        Assert.Equal((253 / 255d, 1d), content.DetailGlass![points]);
        var shade = content.ScreenTones![points];
        Assert.Contains(shade.Image.Rgb, gray => gray < 253);
        var page = new PdfDocument().AddPage(PdfPageSize.A1.Landscape);
        var patterns = new Dictionary<List<(double X, double Y)>, ElevationPrinter.ModelHatch> { [points] = new([], []) };

        ElevationPrinter.DrawContent(page, content with { ModelHatches = patterns }, 20, 10, 10, clipRect: crop);

        Assert.Same(shade.Image, Assert.Single(page.Images));
    }

    [Fact]
    public void DrawContent_PlacesLevelMarkersPastTheCropFrame()
    {
        // The datum ends at x = 1000 but the crop runs to x = 2000: the marker column stands 10 mm past the
        // crop-mapped right edge, not at the datum end, and the row runs out to it. At scale 100 with origin
        // (10, 10) that puts the marker at x = 40 mm and the label text at x = 44 mm.
        var content = new ElevationPrinter.ElevationContent(
            [],
            [(0, "Level 1", 0, 1000)],
            [],
            [],
            [],
            0, -100, 1000, 100);
        var pdf = new PdfDocument();
        PdfPage page = pdf.AddPage(PdfPageSize.A1.Landscape);

        ElevationPrinter.DrawContent(page, content, 100, 10, 10, 1, null, (0, -500, 2000, 500));
        string text = PdfTestContent.Read(pdf);

        var match = System.Text.RegularExpressions.Regex.Match(text, @"([\d.]+) ([\d.]+) Td \(Level 1\)");
        Assert.True(match.Success, "Level 1 label not drawn.");
        Assert.Equal(44 * 72.0 / 25.4, double.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), 1);
    }

    [Fact]
    public void DrawContent_InksLevelMarkersSolid()
    {
        // Only the row itself dashes: the marker circle follows a dash reset, so exactly two dash resets
        // are written for one level row (one after the row, one trailing the block).
        var content = new ElevationPrinter.ElevationContent(
            [],
            [(0, "Level 1", 0, 1000)],
            [],
            [],
            [],
            0, -100, 1000, 100);
        var pdf = new PdfDocument();
        PdfPage page = pdf.AddPage(PdfPageSize.A1.Landscape);

        ElevationPrinter.DrawContent(page, content, 100, 10, 10, 1, null, (0, -500, 2000, 500));
        string text = PdfTestContent.Read(pdf);

        Assert.Equal(2, CountOccurrences(text, "[] 0 d"));
    }

    [Theory]
    [InlineData(0x30, -2.0, false)]
    [InlineData(0x20, -6.0, false)]
    [InlineData(0x20, -5.19921875, true)]
    public void Collect_ProjectsAuthoredLevelEndsAndGridEnvelope(int levelOverrides, double leftFeet, bool elevation)
    {
        var view = SectionView(900, [10, 0, 0]);
        if (elevation)
        {
            view.ViewCrop = new(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -1, -2, 5, 2, true);
            view.ViewAnnotationCropActive = false;
        }
        var wall = QuadWall(600, [[9, -4, 0], [9, 4, 0], [9, 4, 4], [9, -4, 4]], [1, 0, 0]);
        var level = new Element
        {
            Id = 601, Name = "Level 1", CategoryId = (int)BuiltInCategory.OST_Levels,
            NativeRootClassName = "Level", TypeId = 100,
            LevelPlane = new GridPlaneData([-4, -4, 4, 4], [0, 1, 0], [1, 0, 0], [0, 1, 0]),
        };
        Add(level, BuiltInParameter.LEVEL_ELEV, StorageType.Double, 0.0);
        var grid = new Element
        {
            Id = 602, Name = "A", CategoryId = (int)BuiltInCategory.OST_Grids, TypeId = 101,
            Location = new LocationCurve { CurveType = "Line", StartPoint = [5, 2, 0], EndPoint = [6, 2, 0] },
            GridPlane = new GridPlaneData([-1, -2, 1, 8], [5, 2, 0], [1, 0, 0], [0, 0, 1]),
        };
        var levelHead = new Element { Id = 110, FamilyName = elevation ? "Project Level Head" : "M_Level Head - Circle",
            BoundingBox = [0, -0.01, 0, 0.02, 0.01, 0] };
        var gridHead = new Element { Id = 111, FamilyName = elevation ? "Project Grid Head" : "M_Grid Head - Circle",
            BoundingBox = [-0.02, -0.02, 0, 0.02, 0.02, 0] };
        var document = Document(view, wall, level, grid, levelHead, gridHead);
        if (elevation)
            document.RawData.CircularDatumHeadRadiiFeet = new Dictionary<int, double> { [110] = 0.01, [111] = 0.02 };
        document.RawData.DatumHeads = new Dictionary<int, TfBlockDeserializer.DatumHead>
        {
            [100] = new(110, -1), [101] = new(111, 2),
        };
        document.RawData.DatumExtents = new Dictionary<int, TfBlockDeserializer.ViewDatumExtents>
        {
            [view.Id] = new(view.Id, [-1, 0, 0],
                new()
                {
                    [level.Id] = new(-3, 5, (byte)levelOverrides, new([10, 4, 0], [10, 5, -1], [10, 6, -1]),
                        FreeEnd3d: -7),
                }),
        };
        if (!elevation)
            document.RawData.DatumExtents[view.Id].Datums.Add(grid.Id, new(-1, 6, 0x30, null, -2, 8));

        var content = ElevationPrinter.Collect(document, elevation ? "west" : "section", planeView: view,
            viewportScale: elevation ? 50 : null)!;

        var levelLine = Assert.Single(content.NativeLevels!).Value;
        Assert.Equal(leftFeet * FeetToMillimetres, levelLine.Left, 6);
        Assert.Equal(6 * FeetToMillimetres, levelLine.HeadX, 6);
        Assert.Equal(-FeetToMillimetres, levelLine.HeadY, 6);
        Assert.Equal(4 * FeetToMillimetres, levelLine.LineEnd, 6);
        Assert.Equal(0.01 * FeetToMillimetres, levelLine.Radius, 6);
        var gridLine = Assert.Single(content.NativeGrids!).Value;
        Assert.Equal((elevation ? -2 : -1) * FeetToMillimetres, gridLine.Bottom, 6);
        Assert.Equal((elevation ? 6.19921875 : 6) * FeetToMillimetres, gridLine.Top, 6);
        Assert.Equal(0.02 * FeetToMillimetres, gridLine.Radius, 6);
    }

    // A level end that follows the model stops at the annotation crop of a section; an end set in the view does not.
    [Theory]
    [InlineData(0, -3)]
    [InlineData(0x20, -3)]
    [InlineData(0x30, -4)]
    public void Collect_StopsAModelLevelEndAtTheAnnotationCropOfASection(int levelOverrides, double leftFeet)
    {
        var view = SectionView(900, [10, 0, 0]);
        view.ViewCrop = new(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -2, -2, 7, 4, true);
        view.ViewAnnotationCropActive = true;
        // A foot of model on each side at the default scale of 1:100.
        view.ViewAnnotationCrop = (0.01, 0.01, 0.01, 0.01);
        var wall = QuadWall(600, [[9, -1, 0], [9, 4, 0], [9, 4, 3], [9, -1, 3]], [1, 0, 0]);
        var level = new Element
        {
            Id = 601, Name = "Level 1", CategoryId = (int)BuiltInCategory.OST_Levels,
            NativeRootClassName = "Level", TypeId = 100,
            LevelPlane = new GridPlaneData([-40, -4, 4, 4], [0, 1, 0], [1, 0, 0], [0, 1, 0]),
        };
        Add(level, BuiltInParameter.LEVEL_ELEV, StorageType.Double, 0.0);
        var levelHead = new Element { Id = 110, FamilyName = "M_Level Head - Circle",
            BoundingBox = [0, -0.01, 0, 0.02, 0.01, 0] };
        var document = Document(view, wall, level, levelHead);
        document.RawData.DatumHeads = new Dictionary<int, TfBlockDeserializer.DatumHead> { [100] = new(110, -1) };
        document.RawData.DatumExtents = new Dictionary<int, TfBlockDeserializer.ViewDatumExtents>
        {
            [view.Id] = new(view.Id, [-1, 0, 0],
                new() { [level.Id] = new(-5, 5, (byte)levelOverrides, new([10, 4, 0], [10, 5, -1], [10, 6, -1]), FreeEnd3d: -30) }),
        };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        Assert.Equal(leftFeet * FeetToMillimetres, Assert.Single(content.NativeLevels!).Value.Left, 6);
    }

    [Theory]
    [InlineData(14, 15, null, false)]
    [InlineData(0, 15, null, true)]
    [InlineData(9.5, 15, null, true)]
    [InlineData(0, 3, 5.0, false)]
    [InlineData(4, 6, 5.0, true)]
    public void Collect_ShowsALevelInASectionOnlyWhereItsExtentReachesTheVolumeTheSectionLooksInto(
        double from, double to, double? farClip, bool shown)
    {
        // The section at x = 10 looks along -x: a level that ends on the viewer's side of the plane, or begins
        // past the far clip, is not in the view, as the reference leaves it out.
        var view = SectionView(900, [10, 0, 0]);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -5, -1, 5, 5, false)
        {
            FarClip = farClip,
        };
        var wall = QuadWall(600, [[9, -4, 0], [9, 4, 0], [9, 4, 4], [9, -4, 4]], [1, 0, 0]);
        var level = Level(601, "Level 601", 1, "Level");
        level.LevelPlane = new GridPlaneData([from, -30, to, 4], [0, 0, 1], [1, 0, 0], [0, 1, 0]);
        var document = Document(view, wall, level);

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        Assert.Equal(shown, content.Levels.Any(l => l.Label == "Level 601"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Collect_DrawsLevelsWithoutAViewRecordWithTheirModelExtentInACroppedElevation(bool cropped)
    {
        // The level with a saved record in the view carries the level line style; the level beside it has no
        // record, so its head stands at the end of its model extent, clipped to the crop with its margin.
        var view = SectionView(900, [10, 0, 0]);
        if (cropped)
        {
            view.ViewCrop = new(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -1, -2, 5, 2, true);
            view.ViewAnnotationCropActive = false;
        }
        var wall = QuadWall(600, [[9, -4, 0], [9, 4, 0], [9, 4, 4], [9, -4, 4]], [1, 0, 0]);
        Element MakeLevel(int id, double elevation, double half = 4)
        {
            var level = new Element
            {
                Id = id, Name = $"Level {id}", CategoryId = (int)BuiltInCategory.OST_Levels,
                NativeRootClassName = "Level", TypeId = 100,
                LevelPlane = new GridPlaneData([-half, -half, half, half], [0, 1, elevation], [1, 0, 0], [0, 1, 0]),
            };
            Add(level, BuiltInParameter.LEVEL_ELEV, StorageType.Double, elevation);
            return level;
        }
        var recorded = MakeLevel(601, 0);
        var plain = MakeLevel(602, 1);
        var wide = MakeLevel(603, -1, 40);
        var levelHead = new Element { Id = 110, FamilyName = "Project Level Head",
            BoundingBox = [0, -0.01, 0, 0.02, 0.01, 0] };
        var document = Document(view, wall, recorded, plain, wide, levelHead);
        document.RawData.CircularDatumHeadRadiiFeet = new Dictionary<int, double> { [110] = 0.01 };
        document.RawData.DatumHeads = new Dictionary<int, TfBlockDeserializer.DatumHead>
        {
            [100] = new(110, -1, LevelLineCategory: 200),
        };
        document.RawData.DatumExtents = new Dictionary<int, TfBlockDeserializer.ViewDatumExtents>
        {
            [view.Id] = new(view.Id, [-1, 0, 0],
                new()
                {
                    [recorded.Id] = new(-3, 5, 0x30, new([10, 4, 0], [10, 5, -1], [10, 6, -1]), FreeEnd3d: -7),
                }),
        };

        var content = ElevationPrinter.Collect(document, "west", planeView: view, viewportScale: 50)!;

        // Both elevations ink the saved level with the style of the level line, the cropped one or not.
        Assert.Equal(200, content.NativeLevels![0].LineCategory);
        if (!cropped)
        {
            Assert.Single(content.NativeLevels!);
            return;
        }
        var line = Assert.Contains(FeetToMillimetres, content.NativeLevels!);
        Assert.Equal(-3 * FeetToMillimetres, line.Left, 6);
        Assert.Equal(5 * FeetToMillimetres, line.HeadX, 6);
        Assert.Equal(5 * FeetToMillimetres, line.LineEnd, 6);
        Assert.Equal(FeetToMillimetres, line.HeadY, 6);
        Assert.Equal(0.01 * FeetToMillimetres, line.Radius, 6);
        Assert.Equal(200, line.LineCategory);
        // A model extent wider than the crop ends at the crop and its margin on each side.
        double margin = 50 * ElevationPrinter.ModelCropDatumMarginFeetOnPaper;
        var clipped = Assert.Contains(-FeetToMillimetres, content.NativeLevels!);
        Assert.Equal((-1 - margin) * FeetToMillimetres, clipped.Left, 6);
        Assert.Equal((5 + margin) * FeetToMillimetres, clipped.HeadX, 6);
        Assert.Equal(clipped.HeadX, clipped.LineEnd, 6);
    }

    [Theory]
    // The free end follows the model, with the head on the model extent or moved in the view.
    [InlineData(0, 50, true)]
    [InlineData(0x20, 50, true)]
    // An overview section and an end saved in the view keep their own length.
    [InlineData(0, 100, false)]
    [InlineData(0x30, 50, false)]
    public void Collect_EndsASavedModelLevelEndAtTheCropOfAFineSection(byte overrides, int scale, bool cropped)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, scale);
        view.ViewCrop = new(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -1, -2, 5, 2, true);
        view.ViewAnnotationCropActive = false;
        var wall = QuadWall(600, [[9, -4, 0], [9, 4, 0], [9, 4, 4], [9, -4, 4]], [1, 0, 0]);
        var level = new Element
        {
            Id = 601, Name = "Level", CategoryId = (int)BuiltInCategory.OST_Levels,
            NativeRootClassName = "Level", TypeId = 100,
            LevelPlane = new GridPlaneData([-40, -40, 40, 40], [0, 1, 0], [1, 0, 0], [0, 1, 0]),
        };
        Add(level, BuiltInParameter.LEVEL_ELEV, StorageType.Double, 0d);
        var levelHead = new Element { Id = 110, FamilyName = "Project Level Head",
            BoundingBox = [0, -0.01, 0, 0.02, 0.01, 0] };
        var document = Document(view, wall, level, levelHead);
        document.RawData.CircularDatumHeadRadiiFeet = new Dictionary<int, double> { [110] = 0.01 };
        document.RawData.DatumHeads = new Dictionary<int, TfBlockDeserializer.DatumHead>
        {
            [100] = new(110, -1, LevelLineCategory: 200),
        };
        document.RawData.DatumExtents = new Dictionary<int, TfBlockDeserializer.ViewDatumExtents>
        {
            [view.Id] = new(view.Id, [-1, 0, 0],
                new()
                {
                    [level.Id] = new(-20, 5, overrides, new([10, 4, 0], [10, 5, 1], [10, 6, 1]), FreeEnd3d: -40),
                }),
        };

        var content = ElevationPrinter.Collect(document, "section", planeView: view, viewportScale: scale)!;

        double margin = scale * ElevationPrinter.ModelCropDatumMarginFeetOnPaper;
        double expected = cropped ? -1 - margin : 1 + (overrides == 0x30 ? -20 : -40);
        var line = Assert.Contains(0d, content.NativeLevels!);
        Assert.Equal(expected * FeetToMillimetres, line.Left, 6);
        Assert.Equal(6 * FeetToMillimetres, line.HeadX, 6);
    }

    [Theory]
    [InlineData(10, true)]
    [InlineData(9, false)]
    public void DrawNativeDatums_UsesSavedGridLeaderInAnOverviewSection(double leaderPlane, bool drawsLeader)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 200);
        view.ViewAnnotationCropActive = false;
        view.ViewCrop = new(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -5, -2, 5, 7, true);
        var wall = QuadWall(600, [[9, -4, 0], [9, 4, 0], [9, 4, 4], [9, -4, 4]], [1, 0, 0]);
        var grid = new Element
        {
            Id = 602, Name = "A", CategoryId = (int)BuiltInCategory.OST_Grids, TypeId = 101,
            Location = new LocationCurve { CurveType = "Line", StartPoint = [8, 2, 0], EndPoint = [12, 2, 0] },
            GridPlane = new GridPlaneData([-2, -2, 2, 8], [10, 2, 0], [1, 0, 0], [0, 0, 1]),
        };
        var gridHead = new Element { Id = 111, FamilyName = "M_Grid Head - Circle",
            BoundingBox = [-0.02, -0.02, 0, 0.02, 0.02, 0] };
        var document = Document(view, wall, grid, gridHead);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        document.RawData.DatumHeads = new Dictionary<int, TfBlockDeserializer.DatumHead> { [101] = new(111, 2) };
        document.RawData.DatumExtents = new Dictionary<int, TfBlockDeserializer.ViewDatumExtents>
        {
            [view.Id] = new(view.Id, [-1, 0, 0], new()
            {
                [grid.Id] = new(0, 0, 0,
                    new([leaderPlane, 2, 6], [leaderPlane, 3, 7], [leaderPlane, 3, 8]), -2, 8),
            }),
        };

        var content = Assert.IsType<ElevationPrinter.ElevationContent>(
            ElevationPrinter.Collect(document, "section", planeView: view, viewportScale: 200));
        var line = Assert.Single(content.NativeGrids!).Value;
        Assert.Equal(8 * FeetToMillimetres, line.Top, 6);
        Assert.Equal(drawsLeader, line.Leader != null);

        var pdf = new PdfDocument();
        var page = pdf.AddPage(PdfPageSize.A1.Landscape);
        ElevationPrinter.DrawNativeDatums(page, content with { MinX = 0, MinY = 0 }, 200, 0, 0, document, null);
        if (drawsLeader)
        {
            Assert.Contains("8.64 -8.64 m 8.64 25.92 l S", page.Content);
            Assert.Contains("8.64 25.92 m 12.96 30.24 l S", page.Content);
            Assert.Contains("12.96 30.24 m 12.96 34.56 l S", page.Content);
        }
        else
            Assert.Contains("8.64 -8.64 m 8.64 34.56 l S", page.Content);
    }

    [Theory]
    [InlineData(4, false, 20, 0)]
    [InlineData(4, true, 20, 9.19921875)]
    [InlineData(8, true, 8, 8)]
    // Any discipline: a fine section that crops the model but not its annotations bounds the default grid the same way.
    [InlineData(1, false, 20, 0)]
    [InlineData(1, true, 20, 9.19921875)]
    [InlineData(2, true, 8, 8)]
    [InlineData(32, true, 20, 9.19921875)]
    public void Collect_FineCroppedSectionBoundsDefaultGridToTheModelCrop(int discipline, bool crossesSection,
        double envelopeTop, double expectedTop)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 50);
        Add(view, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, discipline);
        view.ViewAnnotationCropActive = false;
        var crop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -5, -1, 5, 5, true);
        view.ViewCrop = crop;
        var wall = QuadWall(600, [[9, -4, 0], [9, 4, 0], [9, 4, 4], [9, -4, 4]], [1, 0, 0]);
        var grid = new Element
        {
            Id = 602, Name = "A", CategoryId = (int)BuiltInCategory.OST_Grids, TypeId = 101,
            Location = new LocationCurve { CurveType = "Line", StartPoint = [5, 2, 0],
                EndPoint = [crossesSection ? 15 : 8, 2, 0] },
            GridPlane = new GridPlaneData([-5, -20, 10, envelopeTop], [5, 2, 0], [1, 0, 0], [0, 0, 1]),
        };
        var gridHead = new Element { Id = 111, FamilyName = "M_Grid Head - Circle", BoundingBox = [-0.02, -0.02, 0, 0.02, 0.02, 0] };
        var document = Document(view, wall, grid, gridHead);
        document.RawData.DatumHeads = new Dictionary<int, TfBlockDeserializer.DatumHead> { [101] = new(111, 2) };
        var content = ElevationPrinter.Collect(document, "section", planeView: view, isDetail: true,
            cropWindow: SheetComposer.CropContentRect(crop), viewportScale: 50)!;
        if (!crossesSection)
        {
            Assert.Empty(content.NativeGrids!);
            return;
        }
        var line = Assert.Single(content.NativeGrids!).Value;
        Assert.Equal((-1 - 4.19921875) * FeetToMillimetres, line.Bottom, 6);
        Assert.Equal(expectedTop * FeetToMillimetres, line.Top, 6);
    }

    // The annotation offsets here are 0.01 ft on paper, far inside the model crop margin of 43/512 ft.
    [Theory]
    [InlineData(50, -5.19921875, 9.19921875)]
    [InlineData(25, -3.099609375, 7.099609375)]
    [InlineData(100, -2, 6)]
    public void Collect_KeepsTheModelCropMarginForADefaultGridOfAFineSectionWithAnAnnotationCrop(int scale,
        double bottom, double top)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, scale);
        view.ViewCrop = new(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -5, -1, 5, 5, true);
        view.ViewAnnotationCropActive = true;
        view.ViewAnnotationCrop = (0.01, 0.01, 0.01, 0.01);
        var wall = QuadWall(600, [[9, -4, 0], [9, 4, 0], [9, 4, 4], [9, -4, 4]], [1, 0, 0]);
        var grid = new Element
        {
            Id = 602, Name = "A", CategoryId = (int)BuiltInCategory.OST_Grids, TypeId = 101,
            Location = new LocationCurve { CurveType = "Line", StartPoint = [5, 2, 0], EndPoint = [15, 2, 0] },
            GridPlane = new GridPlaneData([-5, -20, 10, 20], [5, 2, 0], [1, 0, 0], [0, 0, 1]),
        };
        var gridHead = new Element { Id = 111, FamilyName = "M_Grid Head - Circle", BoundingBox = [-0.02, -0.02, 0, 0.02, 0.02, 0] };
        var document = Document(view, wall, grid, gridHead);
        document.RawData.DatumHeads = new Dictionary<int, TfBlockDeserializer.DatumHead> { [101] = new(111, 2) };

        var content = ElevationPrinter.Collect(document, "section", planeView: view, viewportScale: scale)!;

        var line = Assert.Single(content.NativeGrids!).Value;
        Assert.Equal(bottom * FeetToMillimetres, line.Bottom, 4);
        Assert.Equal(top * FeetToMillimetres, line.Top, 4);
    }

    [Theory]
    [InlineData(4, true, true)]
    [InlineData(8, true, true)]
    [InlineData(8, false, false)]
    [InlineData(32, true, false)]
    [InlineData(4, true, true, BuiltInCategory.OST_StairsRailing)]
    [InlineData(4, true, true, BuiltInCategory.OST_RailingTopRail)]
    [InlineData(4, true, true, BuiltInCategory.OST_StairsRuns)]
    [InlineData(4, true, true, BuiltInCategory.OST_StairsRailingBaluster)]
    [InlineData(4, true, true, BuiltInCategory.OST_GenericModel)]
    [InlineData(4, false, false, BuiltInCategory.OST_GenericModel)]
    public void DrawContent_FadesEngineeringContextOnlyInHiddenLineSections(int discipline, bool hiddenLine, bool faded,
        BuiltInCategory context = BuiltInCategory.OST_Walls)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, discipline);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 50);
        int wallCategory = (int)context;
        const int fixtureCategory = (int)BuiltInCategory.OST_LightingFixtures;
        var wall = QuadWall(600, [[9, -4, 0], [9, -1, 0], [9, -1, 4], [9, -4, 4]], [1, 0, 0], wallCategory);
        var fixture = QuadWall(601, [[9, 1, 0], [9, 4, 0], [9, 4, 4], [9, 1, 4]],
            [1, 0, 0], fixtureCategory);
        var document = Document(view, wall, fixture);
        if (hiddenLine) document.RawData.UnshadedHiddenLineViews = new HashSet<int> { view.Id };
        document.RawData.GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
        {
            [70] = (wallCategory, -1, 1, 1, 255, -3000010),
        };
        document.RawData.PenWidthTable = (new Dictionary<int, double[]> { [50] = [1.25 / 864d] }, []);

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;
        Assert.Contains(content.Edges, edge => edge.CategoryId == wallCategory);
        Assert.Contains(content.Edges, edge => edge.CategoryId == fixtureCategory);
        var pdf = new PdfDocument();
        var page = pdf.AddPage(PdfPageSize.A1.Landscape);
        ElevationPrinter.DrawContent(page, content, 50, 10, 10, 0.82, document, unshadedHiddenLine: hiddenLine);

        Assert.Equal(faded, page.Content.Contains("1.25 w\n0 G\n1 0.6667 0.6667 RG", StringComparison.Ordinal));
        // The fixture stays black: a stroke with no colour of its own after the black state.
        Assert.Matches(@"(?m)^[0-9.]+ w\n0 G\n[0-9.]+ [0-9.]+ m ", page.Content);
    }

    [Theory]
    [InlineData(8, 1, true, true, true)]
    [InlineData(8, 1, false, true, false)]
    [InlineData(8, 1, true, false, false)]
    [InlineData(8, 2, true, true, false)]
    [InlineData(1, 1, true, true, false)]
    public void DrawContent_UsesTheSavedDisplayOfBoundedCoarseElectricalElevations(
        int discipline, int detail, bool shaded, bool bounded, bool electricalDisplay)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, discipline);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, detail);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 50);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0],
            -8, -1, 8, 6, true) { FarClip = bounded ? 5 : null };
        const int wallCategory = (int)BuiltInCategory.OST_Walls;
        const int equipmentCategory = (int)BuiltInCategory.OST_ElectricalEquipment;
        var wall = QuadWall(600, [[9, -5, 0], [9, -2, 0], [9, -2, 4], [9, -5, 4]], [1, 0, 0]);
        var equipment = QuadWall(601, [[8, 2, 0], [8, 5, 0], [8, 5, 4], [8, 2, 4]],
            [1, 0, 0], equipmentCategory);
        var foreground = QuadWall(602, [[11, 6, 0], [11, 7, 0], [11, 7, 4], [11, 6, 4]], [1, 0, 0]);
        var document = Document(view, wall, equipment, foreground);
        if (shaded) document.RawData.ShadedVerticalViewKinds = new Dictionary<int, int> { [view.Id] = 2 };
        document.RawData.GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
        {
            [70] = (wallCategory, -1, 1, 1, 0, -3000010),
            [71] = (equipmentCategory, -1, 1, 2, 255, -3000010),
        };
        document.RawData.PenWidthTable = (new Dictionary<int, double[]> { [50] = [0.5 / 864d, 2d / 864d] }, []);

        var content = ElevationPrinter.Collect(document, "east", planeView: view)!;
        Assert.Equal(!electricalDisplay, content.Faces.Any(face => face.Depth < -10 * FeetToMillimetres - 1));
        var wallFace = Assert.Single(content.Faces.Where(face => Math.Abs(face.Depth + 9 * FeetToMillimetres) < 1e-6));
        Assert.Equal(electricalDisplay ? 1d : (double?)null, content.FaceFills?.GetValueOrDefault(wallFace.Points));

        var page = new PdfDocument().AddPage(PdfPageSize.A1.Landscape);
        ElevationPrinter.DrawContent(page, content, 50, 10, 10, document: document);

        Assert.Equal(electricalDisplay, page.Content.Contains("0.5 w\n0 G\n0.6667 0.6667 0.6667 RG", StringComparison.Ordinal));
        Assert.Equal(electricalDisplay, page.Content.Contains("2 w\n0 G\n1 0 0 RG", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(BuiltInCategory.OST_Walls)]
    [InlineData(BuiltInCategory.OST_GenericModel)]
    public void DrawContent_FadesTheBuildingAroundTheServicesOfAShadedElectricalView(BuiltInCategory background)
    {
        var view = CoarseDuctSection();
        var element = QuadWall(600, [[9, -5, 0], [9, -2, 0], [9, -2, 4], [9, -5, 4]], [1, 0, 0], (int)background);
        var document = Document(view, element);
        document.RawData.ShadedVerticalViewKinds = new Dictionary<int, int> { [view.Id] = 2 };
        document.RawData.GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
        {
            [70] = ((int)background, -1, 1, 1, 0, -3000010),
        };
        document.RawData.PenWidthTable = (new Dictionary<int, double[]> { [50] = [0.5 / 864d] }, []);

        var content = ElevationPrinter.Collect(document, "east", planeView: view)!;
        var face = Assert.Single(content.Faces);
        Assert.Equal(1d, content.FaceFills?[face.Points]);

        var page = new PdfDocument().AddPage(PdfPageSize.A1.Landscape);
        ElevationPrinter.DrawContent(page, content, 50, 10, 10, document: document);

        Assert.Contains("0.6667 0.6667 0.6667 RG", page.Content, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Collect_LetsAGenericModelHideADuctAxisOnlyOutsideAShadedView(bool shaded)
    {
        var view = CoarseDuctSection();
        var model = QuadWall(600, [[9, -6, 0], [9, 6, 0], [9, 6, 5], [9, -6, 5]], [1, 0, 0],
            (int)BuiltInCategory.OST_GenericModel);
        var document = Document(view, model, CoarseDuct(8));
        if (shaded) document.RawData.ShadedVerticalViewKinds = new Dictionary<int, int> { [view.Id] = 2 };
        else document.RawData.UnshadedHiddenLineViews = new HashSet<int> { view.Id };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        Assert.Equal(shaded, HasDuctAxis(content));
    }

    [Theory]
    [InlineData(BuiltInCategory.OST_LightingFixtures, true)]
    [InlineData(BuiltInCategory.OST_Conduit, true)]
    // The joints of other tessellated surfaces still go behind the nearest corner of a facet.
    [InlineData(BuiltInCategory.OST_StructuralColumns, false)]
    public void Collect_LetsAServiceFacetCoverItsOwnEdgeOnlyWhereItIsInFront(BuiltInCategory category, bool kept)
    {
        var view = SectionView(900, [10, 0, 0]);
        var fixture = QuadWall(600, [[8, 0, 0], [8, 2, 0], [8, 2, 2], [8, 0, 2]], [1, 0, 0], (int)category);
        var flat = Assert.Single(fixture.Geometry!.Faces);
        flat.PlaneSurface = false;
        flat.GeometryNode = 11;
        flat.MeshMarker = 1;
        // This facet starts in front of the flat one and has passed behind it halfway up.
        fixture.Geometry.Faces.Add(new GeoFace
        {
            OuterVertices = [[8.5, -1, 0], [8.5, 3, 0], [6, 3, 2], [6, -1, 2]],
            Normal = [2 / Math.Sqrt(10.25), 0, 2.5 / Math.Sqrt(10.25)], GeometryNode = 11, MeshMarker = 2,
        });
        var document = Document(view, fixture);

        var content = ElevationPrinter.Collect(document, "east", planeView: view)!;

        Assert.Equal(kept, content.Edges!.Any(edge => Math.Abs(edge.X1 - 2 * FeetToMillimetres) < 1e-6
            && Math.Abs(edge.X2 - 2 * FeetToMillimetres) < 1e-6
            && Math.Abs(Math.Abs(edge.Y2 - edge.Y1) - 2 * FeetToMillimetres) < 1e-6));
    }

    [Fact]
    public void Collect_PrintsTheSavedCoarseDuctAxisThroughTheArchitecturalContext()
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, 8);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, 1);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0],
            -8, -1, 8, 6, true) { FarClip = 5 };
        const int category = (int)BuiltInCategory.OST_DuctCurves;
        var wall = QuadWall(600, [[9, -6, 0], [9, 6, 0], [9, 6, 5], [9, -6, 5]], [1, 0, 0]);
        var duct = QuadWall(601, [[8, -3, 1], [8, 3, 1], [8, 3, 3], [8, -3, 3]], [1, 0, 0], category);
        duct.MechanicalPlanStrokes = [new([8, -2, 2], [8, 2, 2], -1)];
        var document = Document(view, wall, duct);
        document.RawData.ShadedVerticalViewKinds = new Dictionary<int, int> { [view.Id] = 2 };

        var content = ElevationPrinter.Collect(document, "east", planeView: view)!;

        Assert.Single(content.Faces);
        var axis = Assert.Single(content.Edges.Where(edge => edge.CategoryId == category));
        Assert.Equal(4 * FeetToMillimetres, Math.Abs(axis.X2 - axis.X1), 7);
        Assert.Equal(2 * FeetToMillimetres, axis.Y1, 7);
        Assert.Equal(axis.Y1, axis.Y2);
    }

    private const int PipeCenterStyle = 70;

    private static Element SizedPipe(int id, double[] start, double[] end, double nominal)
    {
        var pipe = new Element { Id = id, CategoryId = (int)BuiltInCategory.OST_PipeCurves };
        pipe.MechanicalPlanStrokes = [new(start, end, -1)];
        Add(pipe, BuiltInParameter.RBS_PIPE_DIAMETER_PARAM, StorageType.Double, nominal);
        return pipe;
    }

    private static void SaveCenterLineStyle(RvtDocument document) =>
        document.RawData.GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
        {
            [PipeCenterStyle] = ((int)BuiltInCategory.OST_PipeCurvesCenterLine, -1, 1, 4, 0, -3000010),
        };

    private static double Length(ElevationPrinter.CollectedEdge edge) =>
        Math.Sqrt(Math.Pow(edge.X2 - edge.X1, 2) + Math.Pow(edge.Y2 - edge.Y1, 2));

    [Theory]
    [InlineData(3, false, false, 3)]
    // Coarse and Medium views print a pipe as one line, with no center line; the line style can be hidden.
    [InlineData(2, false, false, 0)]
    [InlineData(3, true, false, 0)]
    [InlineData(3, false, true, 0)]
    public void Collect_DrawsTheCenterLinesOfPipesInAFineView(int detail, bool styleHidden, bool modelHidden, int count)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, detail);
        if (modelHidden) Add(view, BuiltInParameter.VIEW_MODEL_DISPLAY_MODE, StorageType.Integer, 2);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -8, -1, 8, 6, true) { FarClip = 5 };
        var wall = QuadWall(600, [[6, -5, 0], [6, 5, 0], [6, 5, 5], [6, -5, 5]], [1, 0, 0]);
        var document = Document(view, wall, SizedPipe(601, [8, -2, 2], [8, 2, 2], 0.5),
            SizedPipe(602, [9, 3, 1], [7, 3, 1], 0.25));
        SaveCenterLineStyle(document);
        if (styleHidden)
            document.RawData.ViewHiddenCategories = new Dictionary<int, HashSet<int>>
                { [view.Id] = [(int)BuiltInCategory.OST_PipeCurvesCenterLine] };

        var content = ElevationPrinter.Collect(document, "section", planeView: view);

        var lines = content?.Edges?.Where(edge => edge.ViewLineStyleId == PipeCenterStyle).ToList() ?? [];
        Assert.Equal(count, lines.Count);
        if (count == 0) return;
        // The line along the axis, and a cross with arms of one nominal diameter on the pipe seen end-on.
        Assert.Single(lines, edge => Math.Abs(Length(edge) - 4 * FeetToMillimetres) < 1e-6);
        var cross = lines.Where(edge => Math.Abs(Length(edge) - 0.5 * FeetToMillimetres) < 1e-6).ToList();
        Assert.Equal(2, cross.Count);
        Assert.All(cross, edge => Assert.Equal(3 * FeetToMillimetres, (edge.X1 + edge.X2) / 2, 6));
        Assert.All(lines, edge => Assert.False(edge.Hairline));
    }

    [Theory]
    [InlineData(true, 2)]
    [InlineData(false, 0)]
    public void Collect_KeepsThePipeCrossOverTheFittingAtItsEnd(bool connected, int arms)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, 3);
        var pipe = SizedPipe(601, [8, 0, 2], [7, 0, 2], 0.25);
        var fitting = QuadWall(602, [[9, -1, 1], [9, 1, 1], [9, 1, 3], [9, -1, 3]], [1, 0, 0],
            (int)BuiltInCategory.OST_PipeFitting);
        fitting.Geometry!.Faces[0].PlaneSurface = true;
        fitting.BoundingBox = [8, -1, 1, 9, 1, 3];
        if (connected) pipe.SerializedConnectorGraph = [(0, 0, [(602, 0, 1)])];
        var document = Document(view, pipe, fitting);
        SaveCenterLineStyle(document);

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        Assert.Equal(arms, content.Edges.Count(edge => edge.ViewLineStyleId == PipeCenterStyle));
    }

    [Theory]
    // Square to the view, and running two feet into it over four feet across.
    [InlineData(8, 8)]
    [InlineData(9, 7)]
    public void Collect_KeepsThePipeCenterLineInFrontOfItsOwnBody(double startX, double endX)
    {
        var view = CoarseDuctSection(detail: 3);
        // The front of a pipe of one foot outer diameter, where the line of sight through its axis meets it. It starts
        // short of the end, where that line meets the end of the pipe instead.
        double front = 0.5 * Math.Sqrt(16 + (startX - endX) * (startX - endX)) / 4;
        double nearX = startX + (endX - startX) / 16 + front;
        var pipe = QuadWall(601, [[nearX, -1.75, 1.5], [endX + front, 2, 1.5], [endX + front, 2, 2.5],
            [nearX, -1.75, 2.5]], [4, startX - endX, 0], (int)BuiltInCategory.OST_PipeCurves);
        pipe.MechanicalPlanStrokes = [new([startX, -2, 2], [endX, 2, 2], -1)];
        Add(pipe, BuiltInParameter.RBS_PIPE_DIAMETER_PARAM, StorageType.Double, 0.75);
        Add(pipe, BuiltInParameter.RBS_PIPE_OUTER_DIAMETER, StorageType.Double, 1d);
        var document = Document(view, pipe);
        SaveCenterLineStyle(document);

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        var line = Assert.Single(content.Edges, edge => edge.ViewLineStyleId == PipeCenterStyle);
        Assert.Equal(4 * FeetToMillimetres, Length(line), 6);
    }

    [Fact]
    public void Collect_ClipsThePipeCenterLineToTheViewDepth()
    {
        var view = CoarseDuctSection(detail: 3);
        var wall = QuadWall(600, [[6, -8, 0], [6, 8, 0], [6, 8, 0.5], [6, -8, 0.5]], [1, 0, 0]);
        // The section plane stands at x 10 and the far clip at x 5. Each pipe crosses one of them halfway.
        var document = Document(view, wall, SizedPipe(601, [12, 0, 2], [8, 4, 2], 0.5),
            SizedPipe(602, [7, -6, 3], [3, -2, 3], 0.5));
        SaveCenterLineStyle(document);

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        var lines = content.Edges.Where(edge => edge.ViewLineStyleId == PipeCenterStyle)
            .Select(edge => (From: Math.Min(edge.X1, edge.X2), To: Math.Max(edge.X1, edge.X2)))
            .OrderBy(line => line.From).ToList();
        Assert.Equal(2, lines.Count);
        Assert.Equal(-6 * FeetToMillimetres, lines[0].From, 6);
        Assert.Equal(-4 * FeetToMillimetres, lines[0].To, 6);
        Assert.Equal(2 * FeetToMillimetres, lines[1].From, 6);
        Assert.Equal(4 * FeetToMillimetres, lines[1].To, 6);
    }

    [Fact]
    public void DrawContent_PrintsTheCenterLineOverAShadedPipeAsAHairline()
    {
        var view = CoarseDuctSection(detail: 3);
        var wall = QuadWall(600, [[6, -5, 0], [6, 5, 0], [6, 5, 5], [6, -5, 5]], [1, 0, 0]);
        var document = Document(view, wall, SizedPipe(601, [8, -2, 2], [8, 2, 2], 0.5),
            SizedPipe(602, [9, 3, 1], [7, 3, 1], 0.25));
        SaveCenterLineStyle(document);
        document.RawData.ShadedVerticalViewKinds = new Dictionary<int, int> { [view.Id] = 0 };
        document.RawData.PenWidthTable =
            (new Dictionary<int, double[]> { [50] = [0.3 / 864d, 1d / 864, 1.5 / 864, 2.2 / 864] }, []);

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        var lines = content.Edges.Where(edge => edge.ViewLineStyleId == PipeCenterStyle).ToList();
        Assert.Equal(2 * FeetToMillimetres, Assert.Single(lines, edge => edge.Hairline).Y1, 6);
        Assert.Equal(2, lines.Count(edge => !edge.Hairline));
        var page = new PdfDocument().AddPage(PdfPageSize.A1.Landscape);
        ElevationPrinter.DrawContent(page, content, 50, 10, 10, document: document);
        Assert.Contains("0.3 w", page.Content, StringComparison.Ordinal);
        Assert.Contains("2.2 w", page.Content, StringComparison.Ordinal);
    }

    private static Element CoarseDuctSection(int discipline = 8, int detail = 1)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, discipline);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, detail);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 50);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0],
            -8, -1, 8, 6, true) { FarClip = 5 };
        return view;
    }

    private static Element CoarseDuct(double x)
    {
        var duct = QuadWall(601, [[x, -3, 1], [x, 3, 1], [x, 3, 3], [x, -3, 3]], [1, 0, 0],
            (int)BuiltInCategory.OST_DuctCurves);
        duct.MechanicalPlanStrokes = [new([x, -2, 2], [x, 2, 2], -1)];
        return duct;
    }

    private static bool HasDuctAxis(ElevationPrinter.ElevationContent? content) =>
        content?.Edges?.Any(edge => edge.CategoryId == (int)BuiltInCategory.OST_DuctCurves
            && Math.Abs(edge.Y1 - 2 * FeetToMillimetres) < 1e-7 && edge.Y1 == edge.Y2
            && Math.Abs(Math.Abs(edge.X2 - edge.X1) - 4 * FeetToMillimetres) < 1e-7) == true;

    [Theory]
    [InlineData(8, 1, true, true)]
    [InlineData(4, 1, true, true)]
    [InlineData(8, 1, false, false)]
    [InlineData(8, 2, true, false)]
    [InlineData(1, 1, true, false)]
    public void Collect_DrawsTheDuctAxisAsOneLineInACoarseEngineeringHiddenLineSection(
        int discipline, int detail, bool hiddenLine, bool singleLine)
    {
        var view = CoarseDuctSection(discipline, detail);
        var wall = QuadWall(600, [[9, -6, 0], [9, 6, 0], [9, 6, 5], [9, -6, 5]], [1, 0, 0]);
        var document = Document(view, wall, CoarseDuct(8));
        if (hiddenLine) document.RawData.UnshadedHiddenLineViews = new HashSet<int> { view.Id };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        Assert.Equal(singleLine, HasDuctAxis(content));
    }

    [Theory]
    [InlineData(10.5, false)]
    [InlineData(9.8, true)]
    public void Collect_LeavesOutADuctRunWhoseAxisIsInFrontOfTheCuttingPlane(double axis, bool drawn)
    {
        // The plane at 10 passes through the run: a face of its body lies behind the plane, whichever side its axis is.
        var view = CoarseDuctSection();
        var duct = CoarseDuct(9.5);
        duct.MechanicalPlanStrokes = [new([axis, -2, 2], [axis, 2, 2], -1)];
        duct.BoundingBox = [9.5, -3, 1, 11.5, 3, 3];
        var document = Document(view, duct);
        document.RawData.UnshadedHiddenLineViews = new HashSet<int> { view.Id };

        var content = ElevationPrinter.Collect(document, "section", planeView: view);

        Assert.Equal(drawn, HasDuctAxis(content));
        // Neither the line nor an outline of the body stands in for a run that is left out.
        Assert.Equal(drawn ? 1 : 0, (content?.Edges ?? [])
            .Count(edge => edge.CategoryId == (int)BuiltInCategory.OST_DuctCurves));
    }

    [Theory]
    // A section and an elevation ink the projected edges of every category with that category's pen, hidden line or not.
    [InlineData(true, 0.82)]
    [InlineData(false, 0.82)]
    [InlineData(true, 1.0)]
    [InlineData(false, 1.0)]
    public void DrawContent_InksTheCoarseDuctAxisWithTheProjectionPenOfItsCategory(bool hiddenLine, double faceFill)
    {
        var view = CoarseDuctSection();
        var document = Document(view, CoarseDuct(8));
        if (hiddenLine) document.RawData.UnshadedHiddenLineViews = new HashSet<int> { view.Id };
        document.RawData.GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
        {
            [70] = ((int)BuiltInCategory.OST_DuctCurves, -1, 1, 3, 255, -3000010),
        };
        document.RawData.PenWidthTable = (new Dictionary<int, double[]> { [50] = [0.5 / 864d, 1d / 864, 1.75 / 864] }, []);

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;
        var page = new PdfDocument().AddPage(PdfPageSize.A1.Landscape);
        ElevationPrinter.DrawContent(page, content, 50, 10, 10, faceFill, document, unshadedHiddenLine: hiddenLine);

        Assert.Contains("1.75 w\n", page.Content, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Collect_PrintsTheSavedFlexDuctSplineWithinTheDepthRange(bool hidden)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, 8);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, 1);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0],
            -8, -1, 8, 6, true) { FarClip = 5 };
        const int category = (int)BuiltInCategory.OST_FlexDuctCurves;
        var wall = QuadWall(600, [[9, -6, 0], [9, 6, 0], [9, 6, 5], [9, -6, 5]], [1, 0, 0]);
        var duct = QuadWall(601, [[8, -3, 1], [8, 3, 1], [8, 3, 3], [8, -3, 3]], [1, 0, 0], category);
        var native = new TfBlockDeserializer.NativeParams();
        native.DoubleFields["87:m_pCrv.nodes"] = 2;
        double[][] nodes = [[0, 11, 0, 1, -1, 1, 2], [7, 4, 7, 5, -1, 1, 0]];
        for (int i = 0; i < nodes.Length; i++)
            for (int k = 0; k < nodes[i].Length; k++)
                native.DoubleFields[$"87:m_pCrv.node{i}@{k}"] = nodes[i][k];
        ElementBuilder.ApplyFlexCurveGeometry(native, 3177, (_, _, _, _) => { }, duct);
        var document = Document(view, wall, duct);
        document.RawData.ShadedVerticalViewKinds = new Dictionary<int, int> { [view.Id] = 2 };
        if (hidden) document.RawData.ViewHiddenElements = new Dictionary<int, HashSet<int>> { [view.Id] = [duct.Id] };

        var content = ElevationPrinter.Collect(document, "east", planeView: view)!;

        Assert.Single(content.Faces);
        var edges = content.Edges.Where(edge => edge.CategoryId == category).ToArray();
        if (hidden)
        {
            Assert.Empty(edges);
            return;
        }

        Assert.Equal(FeetToMillimetres, edges.Min(edge => Math.Min(edge.X1, edge.X2)), 7);
        Assert.Equal(6 * FeetToMillimetres, edges.Max(edge => Math.Max(edge.X1, edge.X2)), 7);
        Assert.Contains(edges, edge => Math.Abs(edge.X1 - 3.5 * FeetToMillimetres) < 1e-7
            && Math.Abs(edge.Y1 - 4.75 * FeetToMillimetres) < 1e-7);
    }

    [Theory]
    [InlineData(true, true, -0.75)]
    [InlineData(false, true, -0.75)]
    [InlineData(true, false, 0.0)]
    [InlineData(false, false, 0.0)]
    public void Collect_ScalesTheCoarseDuctEndAtAReciprocalElbowOrTap(
        bool elbow, bool reciprocal, double expectedStart)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, 8);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, 1);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 50);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0],
            -8, -1, 8, 6, true) { FarClip = 5 };
        const int ducts = (int)BuiltInCategory.OST_DuctCurves;
        const int fittings = (int)BuiltInCategory.OST_DuctFitting;
        var duct = new Element
        {
            Id = 600, CategoryId = ducts,
            MechanicalPlanStrokes = [new([8, 0, 2], [8, 4, 2], -1)],
            SerializedConnectorGraph = [(0, 0, [(601, 1, 1)])],
        };
        var fitting = new Element
        {
            Id = 601, CategoryId = fittings,
            MechanicalPlanStrokes = elbow
                ? [new([8, 0, 2], [8, -1, 2], -1), new([8, -1, 2], [7, -1, 2], -1)]
                : [new([8, 0, 2], [8, -1, 2], -1)],
            SerializedConnectorGraph = [(1, 0, [(duct.Id, 0, 1)]), (2, 0, [(602, 0, elbow ? 1 : 2)])],
        };
        var peer = new Element
        {
            Id = 602, CategoryId = ducts,
            MechanicalPlanStrokes = [new([7, -1, 2], [6, -1, 2], -1)],
            SerializedConnectorGraph = reciprocal ? [(0, 0, [(fitting.Id, 2, 1)])] : null,
        };
        var document = Document(view, duct, fitting, peer);
        document.RawData.ShadedVerticalViewKinds = new Dictionary<int, int> { [view.Id] = 2 };
        document.RawData.DuctFittingAnnotationSize = 0.01;

        var content = ElevationPrinter.Collect(document, "east", planeView: view)!;

        var axis = Assert.Single(content.Edges.Where(edge => edge.CategoryId == ducts));
        Assert.Equal(expectedStart * FeetToMillimetres, Math.Min(axis.X1, axis.X2), 6);
        Assert.Equal(4 * FeetToMillimetres, Math.Max(axis.X1, axis.X2), 6);
    }

    [Fact]
    public void Collect_PlacesTheVerticalDuctTapOnTheHostAxis()
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, 8);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, 1);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0],
            -8, -1, 8, 6, true) { FarClip = 5 };
        const int ducts = (int)BuiltInCategory.OST_DuctCurves;
        var branch = new Element
        {
            Id = 600, CategoryId = ducts,
            MechanicalPlanStrokes = [new([8, 0, 3], [8, 0, 5], -1)],
            SerializedConnectorGraph = [(0, 0, [(601, 1, 1)])],
        };
        Add(branch, BuiltInParameter.RBS_CURVE_WIDTH_PARAM, StorageType.Double, 1d);
        var tap = new Element
        {
            Id = 601, CategoryId = (int)BuiltInCategory.OST_DuctFitting,
            MechanicalPlanStrokes = [new([8, 0, 2], [8, 0, 3], -1)],
            SerializedConnectorGraph = [(0, 0, [(602, 2, 2)]), (1, 0, [(branch.Id, 0, 1)])],
        };
        var host = new Element
        {
            Id = 602, CategoryId = ducts,
            MechanicalPlanStrokes = [new([6, 0, 1], [9, 0, 1], -1)],
            SerializedConnectorGraph = [(2, 0, [(tap.Id, 0, 1)])],
        };
        var document = Document(view, branch, tap, host);
        document.RawData.ShadedVerticalViewKinds = new Dictionary<int, int> { [view.Id] = 2 };

        var content = ElevationPrinter.Collect(document, "east", planeView: view)!;

        var lines = content.Edges.Where(edge => edge.CategoryId == ducts).ToArray();
        Assert.Equal(4, lines.Length);
        var axis = Assert.Single(lines.Where(edge => edge.X1 == 0 && edge.X2 == 0));
        Assert.Equal(2 * FeetToMillimetres, Math.Min(axis.Y1, axis.Y2), 6);
        Assert.Equal(5 * FeetToMillimetres, Math.Max(axis.Y1, axis.Y2), 6);
        var bar = Assert.Single(lines.Where(edge => edge.Y1 == edge.Y2));
        Assert.Equal(FeetToMillimetres, Math.Abs(bar.X1 - bar.X2), 6);
        Assert.Equal(FeetToMillimetres, lines.Min(edge => Math.Min(edge.Y1, edge.Y2)), 6);
    }

    [Fact]
    public void Collect_ClipsSavedCoarseDuctFittingStrokesToTheViewPlanes()
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, 8);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, 1);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0],
            -8, -1, 8, 6, true) { FarClip = 5 };
        const int category = (int)BuiltInCategory.OST_DuctFitting;
        var fitting = QuadWall(601, [[8, -3, 1], [8, 3, 1], [8, 3, 3], [8, -3, 3]], [1, 0, 0], category);
        fitting.MechanicalPlanStrokes = [new([11, -2, 2], [8, 1, 2], 70)];
        var document = Document(view, fitting);
        document.RawData.ShadedVerticalViewKinds = new Dictionary<int, int> { [view.Id] = 2 };
        document.RawData.GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
        {
            [70] = (category, -1, 1, 2, 0, -3000010),
        };

        var content = ElevationPrinter.Collect(document, "east", planeView: view)!;

        Assert.Empty(content.Faces);
        var stroke = Assert.Single(content.Edges);
        Assert.Equal(category, stroke.CategoryId);
        Assert.Equal(70, stroke.ViewLineStyleId);
        Assert.Equal(2 * FeetToMillimetres, Math.Abs(stroke.X2 - stroke.X1), 7);
        Assert.Equal(-10 * FeetToMillimetres, stroke.NearDepth!.Value, 7);
        Assert.Equal(-9 * FeetToMillimetres, stroke.MidDepth, 7);
    }

    [Theory]
    [InlineData(false, 0, false, 5)]
    [InlineData(false, 1, false, 6)]
    [InlineData(true, 1, false, 6)]
    [InlineData(true, 1, true, 0)]
    public void Collect_PrintsTheSavedDuctCapAndItsRiseOrDropStrokes(
        bool crossesPlane, int flowDirection, bool hidden, int strokeCount)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, 8);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, 1);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0],
            -8, -1, 8, 6, true) { FarClip = 5 };
        const int ducts = (int)BuiltInCategory.OST_DuctCurves;
        int symbol = crossesPlane ? (int)BuiltInCategory.OST_DuctCurvesRiseDrop : (int)BuiltInCategory.OST_DuctCurvesDrop;
        double x = crossesPlane ? 11 : 9;
        var duct = QuadWall(601, [[x, -1, 1], [x, 1, 1], [x, 1, 3], [x, -1, 3]], [1, 0, 0], ducts);
        duct.Geometry!.Faces[0].PlaneSurface = true;
        duct.MechanicalPlanStrokes = [new([x, 0, 2], [8, 0, 2], -1)];
        duct.SerializedConnectorGraph = [(0, flowDirection, []), (1, flowDirection == 0 ? 0 : 2, [])];
        var document = Document(view, duct);
        document.RawData.ShadedVerticalViewKinds = new Dictionary<int, int> { [view.Id] = 2 };
        if (hidden) document.RawData.ViewHiddenCategories = new Dictionary<int, HashSet<int>> { [view.Id] = [symbol] };

        var content = ElevationPrinter.Collect(document, "east", planeView: view);

        if (hidden)
        {
            Assert.Null(content);
            return;
        }

        Assert.NotNull(content);
        double depth = -Math.Min(x, 10) * FeetToMillimetres;
        Assert.Equal(depth, Assert.Single(content.Faces).Depth, 6);
        Assert.Equal(strokeCount, content.Edges.Count);
        Assert.All(content.Edges, edge =>
        {
            Assert.Equal(symbol, edge.CategoryId);
            Assert.Equal(depth, edge.MidDepth, 6);
        });
    }

    [Theory]
    [InlineData(2, true, 0, false, 5)]
    [InlineData(3, true, 0, false, 5)]
    [InlineData(3, true, 1, false, 6)]
    // A duct beyond the section plane takes the drop symbol, and the rise symbols can be hidden.
    [InlineData(3, false, 1, false, 6)]
    [InlineData(3, true, 1, true, 0)]
    // A view that does not display the model has no duct to mark.
    [InlineData(3, true, 1, false, 0, true)]
    public void Collect_MarksTheEndOfADuctThatAMediumOrFineSectionSeesEndOn(
        int detail, bool crossesPlane, int flowDirection, bool hidden, int strokes, bool modelHidden = false)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, detail);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0],
            -8, -1, 8, 6, true) { FarClip = 5 };
        const int ducts = (int)BuiltInCategory.OST_DuctCurves;
        const int rise = (int)BuiltInCategory.OST_DuctCurvesRiseDrop;
        const int drop = (int)BuiltInCategory.OST_DuctCurvesDrop;
        double x = crossesPlane ? 11 : 9;
        var duct = QuadWall(601, [[x, -1, 1], [x, 1, 1], [x, 1, 3], [x, -1, 3]], [1, 0, 0], ducts);
        duct.Geometry!.Faces[0].PlaneSurface = true;
        duct.MechanicalPlanStrokes = [new([x, 0, 2], [8, 0, 2], -1)];
        duct.SerializedConnectorGraph = [(0, flowDirection, []), (1, flowDirection == 0 ? 0 : 2, [])];
        // A wall beyond the duct keeps the view from being empty.
        var document = Document(view, duct, QuadWall(602, [[7, -3, 0], [7, 3, 0], [7, 3, 5], [7, -3, 5]], [1, 0, 0]));
        if (hidden) document.RawData.ViewHiddenCategories = new Dictionary<int, HashSet<int>> { [view.Id] = [rise] };
        if (modelHidden) Add(view, BuiltInParameter.VIEW_MODEL_DISPLAY_MODE, StorageType.Integer, 2);

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        var marks = content.Edges.Where(edge => edge.CategoryId is rise or drop).ToList();
        Assert.Equal(strokes, marks.Count);
        Assert.All(marks, edge => Assert.Equal(crossesPlane ? rise : drop, edge.CategoryId));
        Assert.Equal(Math.Max(strokes - 4, 0), marks.Count(edge =>
            Math.Abs(Math.Abs(edge.X2 - edge.X1) - 2 * FeetToMillimetres) < 1e-6
            && Math.Abs(Math.Abs(edge.Y2 - edge.Y1) - 2 * FeetToMillimetres) < 1e-6));
        // The end fills at the section plane where the duct is cut, else where it starts.
        if (strokes > 0)
            Assert.Contains(content.Faces, face => Math.Abs(face.Depth + Math.Min(x, 10) * FeetToMillimetres) < 1e-6);
    }

    [Theory]
    [InlineData(2, true, true)]  // cross
    [InlineData(4, true, false)] // slash
    [InlineData(6, false, true)] // backslash
    [InlineData(0, false, false)] // no symbol
    // The shape of a wye is not drawn: the connector directions decide, here unresolved.
    [InlineData(8, true, false)]
    public void Collect_TakesTheMarksOfADuctEndFromTheSystemTypeItStores(int symbol, bool slash, bool backslash)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, 3);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0],
            -8, -1, 8, 6, true) { FarClip = 5 };
        const int rise = (int)BuiltInCategory.OST_DuctCurvesRiseDrop;
        var duct = QuadWall(601, [[11, -1, 1], [11, 1, 1], [11, 1, 3], [11, -1, 3]], [1, 0, 0],
            (int)BuiltInCategory.OST_DuctCurves);
        duct.Geometry!.Faces[0].PlaneSurface = true;
        duct.MechanicalPlanStrokes = [new([11, 0, 2], [8, 0, 2], -1)];
        duct.SerializedConnectorGraph = [(0, 0, []), (1, 0, [])];
        duct.SerializedCurveSystemTypeId = 700;
        var systemType = new Element { Id = 700 };
        Add(systemType, BuiltInParameter.RBS_SYSTEM_RISEDROP_PARAM, StorageType.Integer, symbol);
        var document = Document(view, duct, systemType,
            QuadWall(602, [[7, -3, 0], [7, 3, 0], [7, 3, 5], [7, -3, 5]], [1, 0, 0]));
        document.RawData.GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
        {
            [70] = (rise, -1, 1, 4, 0, -3000010),
        };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        var marks = content.Edges.Where(edge => edge.CategoryId == rise).ToList();
        Assert.All(marks, edge => Assert.Equal(70, edge.ViewLineStyleId));
        // A slash climbs to the right, a backslash falls.
        var climbs = marks.Where(edge => Math.Abs(edge.X2 - edge.X1) > 1 && Math.Abs(edge.Y2 - edge.Y1) > 1)
            .Select(edge => (edge.X2 - edge.X1) * (edge.Y2 - edge.Y1) > 0).ToList();
        Assert.Equal(slash, climbs.Contains(true));
        Assert.Equal(backslash, climbs.Contains(false));
        Assert.Equal(4 + climbs.Count, marks.Count);
    }

    [Theory]
    [InlineData(3, true)]
    // A Coarse section of another discipline still cuts the near side away.
    [InlineData(1, false)]
    public void Collect_KeepsTheWholeDuctThatAMediumOrFineSectionPassesThrough(int detail, bool whole)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, detail);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0],
            -8, -1, 8, 6, true) { FarClip = 5 };
        const int ducts = (int)BuiltInCategory.OST_DuctCurves;
        // The near side, the top and the far side of a duct that runs along the section plane.
        var duct = QuadWall(601, [[11, -1, 1], [11, 1, 1], [11, 1, 3], [11, -1, 3]], [1, 0, 0], ducts);
        duct.Geometry!.Faces.Add(QuadWall(601, [[9, -1, 1], [9, -1, 3], [9, 1, 3], [9, 1, 1]], [-1, 0, 0], ducts)
            .Geometry!.Faces[0]);
        duct.Geometry.Faces.Add(QuadWall(601, [[9, -1, 3], [11, -1, 3], [11, 1, 3], [9, 1, 3]], [0, 0, 1], ducts)
            .Geometry!.Faces[0]);
        foreach (var face in duct.Geometry.Faces) face.PlaneSurface = true;
        duct.MechanicalPlanStrokes = [new([10, -1, 2], [10, 1, 2], -1)];
        var document = Document(view, duct, QuadWall(602, [[7, -3, 0], [7, 3, 0], [7, 3, 5], [7, -3, 5]], [1, 0, 0]));
        document.RawData.GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
        {
            [70] = (ducts, -1, 1, 5, 0, -3000010),
        };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        Assert.Equal(whole, content.Faces.Any(face => Math.Abs(face.Depth + 11 * FeetToMillimetres) < 1e-6));
    }

    [Fact]
    public void Collect_FillsACutDuctEndThatMovingToThePlaneRoundsPastIt()
    {
        // Moving the end from x = 12 to a plane just short of x = 1 lands it one step in front of the plane.
        double origin = Math.BitDecrement(1.0);
        var view = SectionView(900, [origin, 0, 0]);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, 3);
        view.ViewCrop = new ViewCropFrame(origin, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -8, -1, 8, 6, true);
        var duct = QuadWall(601, [[12, -1, 1], [12, 1, 1], [12, 1, 3], [12, -1, 3]], [1, 0, 0],
            (int)BuiltInCategory.OST_DuctCurves);
        duct.Geometry!.Faces[0].PlaneSurface = true;
        duct.MechanicalPlanStrokes = [new([12, 0, 2], [-2, 0, 2], -1)];
        var document = Document(view, duct, QuadWall(602, [[-3, -3, 0], [-3, 3, 0], [-3, 3, 5], [-3, -3, 5]], [1, 0, 0]));

        // The view has no far clipping, which marks the ends all the same.
        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        Assert.Contains(content.Faces, face => face.Points.Count == 4
            && Math.Abs(face.Depth + origin * FeetToMillimetres) < 1e-6);
        Assert.Equal(5, content.Edges.Count(edge => edge.CategoryId == (int)BuiltInCategory.OST_DuctCurvesRiseDrop));
    }

    [Fact]
    public void Collect_KeepsTheLinesThatCoincideWithTheOutlineOfADuctEnd()
    {
        var view = SectionView(900, [0, 0, 0]);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, 3);
        view.ViewCrop = new ViewCropFrame(0, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -8, -1, 8, 6, true);
        var duct = QuadWall(601, [[2, -1, 1], [2, 1, 1], [2, 1, 3], [2, -1, 3]], [1, 0, 0],
            (int)BuiltInCategory.OST_DuctCurves);
        duct.Geometry!.Faces[0].PlaneSurface = true;
        duct.MechanicalPlanStrokes = [new([2, 0, 2], [-2, 0, 2], -1)];
        // Behind the duct, one body has its outline, 0.3 mm off as models store it, and one lies inside it.
        var same = QuadWall(602, [[-2, -1.001, .999], [-2, 1.001, .999], [-2, 1.001, 3.001], [-2, -1.001, 3.001]],
            [1, 0, 0], (int)BuiltInCategory.OST_DuctFitting);
        var inside = QuadWall(603, [[-2, -.5, 1.5], [-2, .5, 1.5], [-2, .5, 2.5], [-2, -.5, 2.5]], [1, 0, 0],
            (int)BuiltInCategory.OST_DuctFitting);

        var content = ElevationPrinter.Collect(Document(view, duct, same, inside), "section", planeView: view)!;

        var behind = content.Edges.Where(edge => edge.CategoryId == (int)BuiltInCategory.OST_DuctFitting).ToList();
        Assert.Equal(4, behind.Count);
        Assert.All(behind, edge => Assert.True(Math.Abs(edge.X2 - edge.X1) > 600 || Math.Abs(edge.Y2 - edge.Y1) > 600));
    }

    [Theory]
    [InlineData(2, true, false, 6)]
    [InlineData(3, true, false, 6)]
    [InlineData(3, false, false, 0)]
    [InlineData(3, true, true, 0)]
    public void Collect_CrossesACableTrayThatAMediumOrFineSectionCuts(
        int detail, bool crossesPlane, bool hidden, int strokes)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, detail);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0],
            -8, -1, 8, 6, true) { FarClip = 5 };
        const int rise = (int)BuiltInCategory.OST_CableTrayRiseDrop;
        double x = crossesPlane ? 11 : 9;
        var tray = QuadWall(601, [[x, -1, 1], [x, 1, 1], [x, 1, 2], [x, -1, 2]], [1, 0, 0],
            (int)BuiltInCategory.OST_CableTray);
        tray.Geometry!.Faces[0].PlaneSurface = true;
        tray.CarrierStrokes = [new([x, 0, 1.5], [8, 0, 1.5], -1)];
        var document = Document(view, tray, QuadWall(602, [[7, -3, 0], [7, 3, 0], [7, 3, 5], [7, -3, 5]], [1, 0, 0]));
        document.RawData.GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
        {
            [70] = (rise, -1, 1, 1, 0x7f00, -3000010),
        };
        if (hidden) document.RawData.ViewHiddenCategories = new Dictionary<int, HashSet<int>> { [view.Id] = [rise] };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        // The outline and both diagonals, in the rise symbol's own line style.
        var marks = content.Edges.Where(edge => edge.CategoryId == rise).ToList();
        Assert.Equal(strokes, marks.Count);
        Assert.All(marks, edge => Assert.Equal(70, edge.ViewLineStyleId));
        Assert.Equal(strokes == 0 ? 0 : 2, marks.Count(edge =>
            Math.Abs(Math.Abs(edge.X2 - edge.X1) - 2 * FeetToMillimetres) < 1e-6
            && Math.Abs(Math.Abs(edge.Y2 - edge.Y1) - FeetToMillimetres) < 1e-6));
    }

    [Theory]
    [InlineData(BuiltInCategory.OST_DuctTerminal, true, 4)]
    // Seen from behind, the face is not drawn; other categories keep dropping a face seen this steeply.
    [InlineData(BuiltInCategory.OST_DuctTerminal, false, 0)]
    [InlineData(BuiltInCategory.OST_Furniture, true, 0)]
    public void Collect_OutlinesAServiceFaceSeenSteeply(BuiltInCategory category, bool front, int outline)
    {
        var view = SectionView(900, [10, 0, 0]);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0],
            -8, -1, 8, 6, true) { FarClip = 5 };
        // The sloped frame of a ceiling diffuser seen from the side: its normal is nearly across the view.
        var face = QuadWall(601, [[9, -2, 1], [9, 2, 1], [8, 2, 1.2], [8, -2, 1.2]],
            front ? [0.196, 0, 0.981] : [-0.196, 0, 0.981], (int)category);
        face.Geometry!.Faces[0].PlaneSurface = true;
        var document = Document(view, face, QuadWall(602, [[6, -3, 3], [6, 3, 3], [6, 3, 5], [6, -3, 5]], [1, 0, 0]));

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        Assert.Equal(outline, content.Edges.Count(edge => edge.CategoryId == (int)category));
    }

    [Theory]
    [InlineData(BuiltInCategory.OST_MechanicalEquipment, false, "east", false)]
    [InlineData(BuiltInCategory.OST_MechanicalEquipment, true, "east", true)]
    [InlineData(BuiltInCategory.OST_MechanicalEquipment, true, "section", true)]
    [InlineData(BuiltInCategory.OST_FlexDuctCurves, false, "east", false)]
    [InlineData(BuiltInCategory.OST_FlexDuctCurves, true, "east", true)]
    [InlineData(BuiltInCategory.OST_DuctTerminal, false, "east", false)]
    [InlineData(BuiltInCategory.OST_DuctTerminal, true, "east", true)]
    [InlineData(BuiltInCategory.OST_PipeFitting, true, "east", true)]
    [InlineData(BuiltInCategory.OST_LightingFixtures, false, "east", false)]
    [InlineData(BuiltInCategory.OST_LightingFixtures, true, "east", true)]
    [InlineData(BuiltInCategory.OST_LightingFixtures, false, "section", false)]
    [InlineData(BuiltInCategory.OST_LightingFixtures, true, "section", true)]
    [InlineData(BuiltInCategory.OST_Furniture, true, "east", false)]
    public void Collect_PaintsServicesThroughContextOnlyInShadedElectricalElevation(
        BuiltInCategory serviceCategory, bool shaded, string direction, bool throughContext)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, 8);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, 1);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 50);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0],
            -8, -1, 8, 6, true) { FarClip = 5 };
        int category = (int)serviceCategory;
        var wall = QuadWall(600, [[9, -6, 0], [9, 6, 0], [9, 6, 5], [9, -6, 5]], [1, 0, 0]);
        // A planar wall face also covers the fixture edges that are clipped by span.
        wall.Geometry!.Faces[0].PlaneSurface = true;
        var equipment = QuadWall(601, [[8, -2, 1], [8, 2, 1], [8, 2, 4], [8, -2, 4]], [1, 0, 0], category);
        var document = Document(view, wall, equipment);
        if (shaded) document.RawData.ShadedVerticalViewKinds = new Dictionary<int, int> { [view.Id] = 2 };

        var content = ElevationPrinter.Collect(document, direction, planeView: view)!;

        Assert.Equal(2, content.Faces.Count);
        bool shadedThrough = shaded && throughContext;
        Assert.Equal(-(shadedThrough ? 8 : 9) * FeetToMillimetres, content.Faces[^1].Depth, 6);
        Assert.Equal(shadedThrough, content.Edges.Any(edge => edge.CategoryId == category));
    }

    [Theory]
    [InlineData(BuiltInCategory.OST_PipeCurves, true, 8, true)]
    [InlineData(BuiltInCategory.OST_PipeFitting, true, 8, true)]
    [InlineData(BuiltInCategory.OST_FlexDuctCurves, true, 8, true)]
    [InlineData(BuiltInCategory.OST_PipeCurves, false, 8, false)]
    [InlineData(BuiltInCategory.OST_PipeCurves, true, 4, false)]
    public void Collect_ProjectsSavedCurvedServiceFacesInFineShadedElectricalSections(
        BuiltInCategory category, bool shadingWithEdges, double depthX, bool visible)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, 8);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, 3);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 50);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0],
            -5, -1, 5, 6, true) { FarClip = 5 };

        var wall = QuadWall(600, [[7, -4, 0], [7, -2, 0], [7, -2, 5], [7, -4, 5]], [1, 0, 0]);
        var service = QuadWall(601,
            [[depthX, 0, 1], [depthX, 0.25, 1], [depthX, 0.25, 1.05], [depthX, 0, 1.05]],
            [1, 0, 0], (int)category);
        service.Geometry!.Faces[0].CurvedSurface = true;
        var document = Document(view, wall, service);
        if (shadingWithEdges)
            document.RawData.ShadedVerticalViewKinds = new Dictionary<int, int> { [view.Id] = 0 };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        Assert.Equal(shadingWithEdges, content.ShadedElectricalView);
        Assert.Equal(visible ? 2 : 1, content.Faces.Count);
        Assert.Equal(visible, content.Edges.Any(edge => edge.CategoryId == (int)category));
        var wallFace = content.Faces.Single(face => face.Depth == -7 * FeetToMillimetres);
        Assert.Equal(shadingWithEdges ? 1 : (double?)null, content.FaceFills?.GetValueOrDefault(wallFace.Points));
    }

    [Theory]
    [InlineData(false, 0, 5)]
    // The file can wind one half of a round the other way round.
    [InlineData(true, 0, 5)]
    // The silhouette of the round stays inside the outline of a wider body behind it.
    [InlineData(false, 1, 5)]
    [InlineData(true, 1, 5)]
    // A second body in front of the lower part of the round hides that part of its silhouette.
    [InlineData(false, 2, 5)]
    // A family the far clip passes through has no outline.
    [InlineData(false, 0, 0.5)]
    public void Collect_OutlinesTheWholeServiceFamilyThatAFineShadedElectricalSectionPassesThrough(
        bool reversedHalf, int bodies, double farClip)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, 8);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, 3);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 50);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0],
            -5, -1, 5, 6, true) { FarClip = farClip };
        const int category = (int)BuiltInCategory.OST_MechanicalEquipment;
        // A round about an upright axis on the section plane, stored as two halves of one cylinder. Its narrow facet
        // from 80 to 82 degrees is seen steeply, and the joint at 82 degrees is where the round turns away from the view.
        double[] angles = [0, 80, 82, 180, 270];
        var bottom = angles.Select(angle => new[]
            { 10 + Math.Cos(angle * Math.PI / 180), Math.Sin(angle * Math.PI / 180), 1 }).ToArray();
        var top = bottom.Select(point => new[] { point[0], point[1], 3d }).ToArray();
        var faces = new List<GeoFace>
        {
            new() { PlaneSurface = true, Normal = [0, 0, -1], OuterVertices = [.. Enumerable.Reverse(bottom)] },
            new() { PlaneSurface = true, Normal = [0, 0, 1], OuterVertices = [.. top] },
        };
        for (int i = 0; i < angles.Length; i++)
        {
            int next = (i + 1) % angles.Length;
            double middle = (angles[i] + (next == 0 ? 360 : angles[next])) / 2 * Math.PI / 180;
            double[] normal = [Math.Cos(middle), Math.Sin(middle), 0];
            List<double[]> ring = [bottom[i], bottom[next], top[next], top[i]];
            uint marker = angles[i] < 180 ? 11u : 12u;
            if (reversedHalf && marker == 11)
            {
                ring.Reverse();
                normal = [-normal[0], -normal[1], 0];
            }
            faces.Add(new() { Normal = normal, GeometryNode = 11, MeshMarker = marker, OuterVertices = ring });
        }
        var solids = new List<GeoBrepSolid> { new() { IsClosed = true, FaceIndices = [.. Enumerable.Range(0, faces.Count)] } };
        // A box behind the round, wider than it, and one in front of its lower part.
        foreach (var (near, far, height) in new[] { (7.5, 8.5, 3.5), (11.2, 11.5, 2.5) }.Take(bodies))
        {
            int first = faces.Count;
            double[][] box = [[near, -2, 0.5], [far, -2, 0.5], [far, 2, 0.5], [near, 2, 0.5]];
            var lid = box.Select(point => new[] { point[0], point[1], height }).ToArray();
            faces.Add(new() { PlaneSurface = true, Normal = [0, 0, -1], OuterVertices = [.. Enumerable.Reverse(box)] });
            faces.Add(new() { PlaneSurface = true, Normal = [0, 0, 1], OuterVertices = [.. lid] });
            double[][] normals = [[0, -1, 0], [1, 0, 0], [0, 1, 0], [-1, 0, 0]];
            for (int i = 0; i < box.Length; i++)
                faces.Add(new()
                {
                    PlaneSurface = true, Normal = normals[i],
                    OuterVertices = [box[i], box[(i + 1) % box.Length], lid[(i + 1) % box.Length], lid[i]],
                });
            solids.Add(new() { IsClosed = true, FaceIndices = [.. Enumerable.Range(first, faces.Count - first)] });
        }
        var fan = new Element
        {
            Id = 601, CategoryId = category,
            NativeRootClassName = "FamilyInstance", NativeRootClassChain = ["FamilyInstance"],
            Geometry = new()
            {
                Faces = faces, BrepSolids = solids,
                MeshNodes = [new GeometryNode(11, 0, [Half(11, 0), Half(12, Math.PI)], 3)],
            },
        };
        var wall = QuadWall(602, [[7, -3, 0], [7, 3, 0], [7, 3, 5], [7, -3, 5]], [1, 0, 0]);
        var document = Document(view, fan, wall);
        document.RawData.ShadedVerticalViewKinds = new Dictionary<int, int> { [view.Id] = 0 };
        // A category with a projection style only is never cut.
        document.RawData.GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
        {
            [70] = (category, -1, 1, 5, 0, -3000010),
        };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        if (farClip < 1)
        {
            Assert.DoesNotContain(content.Edges, edge => edge.SilhouetteOwnerId == fan.Id);
            return;
        }
        // The half in front of the plane stays, its narrow facet too. Only the silhouettes stand upright: no joint of
        // facets seen from one side is drawn.
        Assert.Contains(content.Faces, face => face.Depth < -10.25 * FeetToMillimetres);
        double[] narrow = [Math.Sin(80 * Math.PI / 180) * FeetToMillimetres, Math.Sin(82 * Math.PI / 180) * FeetToMillimetres];
        Assert.Contains(content.Faces, face => Math.Abs(face.Points.Min(point => point.X) - narrow[0]) < 1e-6
            && Math.Abs(face.Points.Max(point => point.X) - narrow[1]) < 1e-6);
        var uprights = content.Edges.Where(edge => edge.CategoryId == category && Math.Abs(edge.X2 - edge.X1) < 1e-6)
            .Select(edge => Math.Round(edge.X1 / FeetToMillimetres, 6)).Distinct().Order().ToArray();
        double silhouette = Math.Round(Math.Sin(82 * Math.PI / 180), 6);
        Assert.Equal(bodies > 0 ? [-2, -1, silhouette, 2] : [-1, silhouette], uprights);
        if (bodies == 2)
        {
            var visible = content.Edges.Where(edge => edge.CategoryId == category && Math.Abs(edge.X1 + FeetToMillimetres) < 1e-6
                && Math.Abs(edge.X2 + FeetToMillimetres) < 1e-6).ToArray();
            Assert.Equal(2.5 * FeetToMillimetres, visible.Min(edge => Math.Min(edge.Y1, edge.Y2)), 3);
            Assert.Equal(3 * FeetToMillimetres, visible.Max(edge => Math.Max(edge.Y1, edge.Y2)), 3);
        }

        static BrFace Half(int marker, double angle) => new()
        {
            Marker = marker, SurfaceKind = SurfaceKind.Cylinder, Loops = [],
            Cylinder = new()
            {
                Radius = 1, Origin = [10, 0, 1], Axis = [0, 0, 1], Ref = [1, 0, 0], UScale = 1,
                AngleLo = angle, AngleHi = angle + Math.PI, HeightLo = 0, HeightHi = 2,
            },
        };
    }

    [Theory]
    [InlineData(BuiltInCategory.OST_DuctCurves, 4, 1, true, true, false)]
    [InlineData(BuiltInCategory.OST_PipeCurves, 16, 2, true, true, false)]
    [InlineData(BuiltInCategory.OST_DuctCurves, 8, 1, true, true, false)]
    // A Fine shaded electrical section draws them too.
    [InlineData(BuiltInCategory.OST_DuctCurves, 8, 1, true, true, true)]
    [InlineData(BuiltInCategory.OST_DuctCurves, 8, 0, true, false, true)]
    // Only another duct or pipe leaves a hidden line; anything else hides what is behind it.
    [InlineData(BuiltInCategory.OST_GenericModel, 4, 1, true, false, false)]
    // An architectural view, a view without hidden lines and a document that turns them off show none.
    [InlineData(BuiltInCategory.OST_DuctCurves, 1, 1, true, false, false)]
    [InlineData(BuiltInCategory.OST_DuctCurves, 4, 0, true, false, false)]
    [InlineData(BuiltInCategory.OST_DuctCurves, 4, 1, false, false, false)]
    public void Collect_DrawsTheEdgesThatAnotherServiceHidesWithTheMepHiddenLineStyle(
        BuiltInCategory coverCategory, int discipline, int hiddenLineMode, bool drawHiddenLines, bool hiddenLines,
        bool shaded)
    {
        const int lineStyle = 500, hiddenStyle = 71;
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, discipline);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, 3);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 50);
        if (shaded)
            view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0],
                -5, -1, 5, 6, true) { FarClip = 5 };
        // A duct, pipe or other body in front of an air terminal that reaches out beside it.
        var cover = QuadWall(600, [[9, -3, 1], [9, 3, 1], [9, 3, 2], [9, -3, 2]], [1, 0, 0], (int)coverCategory);
        var terminal = QuadWall(601, [[8, 2, 1.25], [8, 4, 1.25], [8, 4, 1.75], [8, 2, 1.75]], [1, 0, 0],
            (int)BuiltInCategory.OST_DuctTerminal);
        var document = Document(view, cover, terminal);
        document.RawData.ViewHiddenLineModes = new Dictionary<int, int> { [view.Id] = hiddenLineMode };
        if (shaded) document.RawData.ShadedVerticalViewKinds = new Dictionary<int, int> { [view.Id] = 0 };
        document.RawData.MepHiddenLines = new(drawHiddenLines, lineStyle, 0, 0, 0);
        document.RawData.GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
        {
            [hiddenStyle] = (lineStyle, -1, 1, 1, 0, 0),
        };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        var terminalEdges = content.Edges.Where(edge => edge.CategoryId == (int)BuiltInCategory.OST_DuctTerminal)
            .ToArray();
        string[] hidden = [.. terminalEdges.Where(edge => edge.ViewLineStyleId == hiddenStyle).Select(EndsInFeet).Order()];
        Assert.Equal(hiddenLines ? ["2,1.25-2,1.75", "2,1.25-3,1.25", "2,1.75-3,1.75"] : [], hidden);
        // The part beside the cover stays a visible line.
        string[] visible = [.. terminalEdges.Where(edge => edge.ViewLineStyleId == 0).Select(EndsInFeet).Order()];
        Assert.Equal(["3,1.25-4,1.25", "3,1.75-4,1.75", "4,1.25-4,1.75"], visible);
    }

    [Theory]
    // Gaps of 0.25 ft inside and 0.5 ft outside the outline of the duct in front at 1:50, square to an upright side.
    [InlineData(3, 0.005, 0.01, "2,1.25-2,1.75;2,1.25-2.75,1.25;2,1.75-2.75,1.75",
        "3.5,1.25-4,1.25;3.5,1.75-4,1.75;4,1.25-4,1.75")]
    // Gaps of 0.1 ft and 0.15 ft square to a side at 45 degrees: the edges lose them times the square root of two.
    [InlineData(4, 0.002, 0.003, "2,1.25-2,1.75;2,1.25-3.108579,1.25;2,1.75-3.608579,1.75",
        "3.462132,1.25-4,1.25;3.962132,1.75-4,1.75;4,1.25-4,1.75")]
    public void Collect_LeavesTheMepHiddenLineGapsWhereAnEdgePassesBehindAnotherService(double coverTopEnd,
        double insideGap, double outsideGap, string hiddenLines, string visibleLines)
    {
        const int lineStyle = 500, hiddenStyle = 71;
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, 4);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, 3);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 50);
        var cover = QuadWall(600, [[9, -3, 1], [9, 3, 1], [9, coverTopEnd, 2], [9, -3, 2]], [1, 0, 0],
            (int)BuiltInCategory.OST_DuctCurves);
        var terminal = QuadWall(601, [[8, 2, 1.25], [8, 4, 1.25], [8, 4, 1.75], [8, 2, 1.75]], [1, 0, 0],
            (int)BuiltInCategory.OST_DuctTerminal);
        var document = Document(view, cover, terminal);
        document.RawData.ViewHiddenLineModes = new Dictionary<int, int> { [view.Id] = 1 };
        document.RawData.MepHiddenLines = new(true, lineStyle, insideGap, outsideGap, 0);
        document.RawData.GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
        {
            [hiddenStyle] = (lineStyle, -1, 1, 1, 0, 0),
        };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        var terminalEdges = content.Edges.Where(edge => edge.CategoryId == (int)BuiltInCategory.OST_DuctTerminal)
            .ToArray();
        // The end that the duct hides whole keeps its corners: it meets no visible line.
        Assert.Equal(hiddenLines.Split(';'),
            terminalEdges.Where(edge => edge.ViewLineStyleId == hiddenStyle).Select(EndsInFeet).Order());
        Assert.Equal(visibleLines.Split(';'),
            terminalEdges.Where(edge => edge.ViewLineStyleId == 0).Select(EndsInFeet).Order());
    }

    [Theory]
    // A Fine hidden-line engineering section outlines the pipe and draws the part that a duct in front hides as a
    // hidden line; the duct the section cuts hides what is behind its cut without one.
    [InlineData(4, 3, true)]
    [InlineData(8, 3, true)]
    // An architectural section and a Medium one leave the patches out.
    [InlineData(1, 3, false)]
    [InlineData(4, 2, false)]
    public void Collect_OutlinesAPipeSavedAsCylinderPatchesInAFineHiddenLineEngineeringSection(int discipline,
        int detailLevel, bool outlined)
    {
        const int lineStyle = 500, hiddenStyle = 71;
        const double radius = 0.05;
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, discipline);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, detailLevel);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 50);
        // An upright pipe behind the section plane, saved as four quarter patches of one cylinder with three facets
        // each and no mesh of its own, as Revit saves a pipe.
        var faces = new List<GeoFace>();
        for (int i = 0; i < 12; i++)
        {
            double from = i * 30 * Math.PI / 180, to = (i + 1) * 30 * Math.PI / 180, middle = (from + to) / 2;
            double[] Corner(double angle, double z) => [8 + radius * Math.Cos(angle), radius * Math.Sin(angle), z];
            faces.Add(new()
            {
                Normal = [Math.Cos(middle), Math.Sin(middle), 0], CurvedSurface = true, GeometryNode = 1,
                SourceFace = 6 + (uint)(i / 3), AnalyticCylinderRadius = radius,
                OuterVertices = [Corner(from, 1), Corner(to, 1), Corner(to, 3), Corner(from, 3)],
            });
        }
        var pipe = new Element
        {
            Id = 600, CategoryId = (int)BuiltInCategory.OST_PipeCurves,
            Geometry = new()
            {
                Faces = faces,
                MeshNodes = [new GeometryNode(1, 0, [.. Enumerable.Range(0, 4).Select(Quarter)], 3)],
            },
        };
        // A duct in front of the pipe and the cut of one the section passes through.
        var duct = QuadWall(601, [[9, -1, 1.5], [9, 1, 1.5], [9, 1, 2], [9, -1, 2]], [1, 0, 0],
            (int)BuiltInCategory.OST_DuctCurves);
        var cutDuct = QuadWall(602, [[10, -1, 2.5], [10, 1, 2.5], [10, 1, 2.8], [10, -1, 2.8]], [1, 0, 0],
            (int)BuiltInCategory.OST_DuctCurves);
        var document = Document(view, pipe, duct, cutDuct);
        document.RawData.UnshadedHiddenLineViews = new HashSet<int> { view.Id };
        document.RawData.ViewHiddenLineModes = new Dictionary<int, int> { [view.Id] = 1 };
        document.RawData.MepHiddenLines = new(true, lineStyle, 0, 0, 0);
        document.RawData.GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
        {
            [hiddenStyle] = (lineStyle, -1, 1, 1, 0, 0),
        };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        var pipeEdges = content.Edges.Where(edge => edge.CategoryId == (int)BuiltInCategory.OST_PipeCurves
            && Math.Abs(edge.X1 - edge.X2) < 1e-6).ToArray();
        if (!outlined)
        {
            Assert.Empty(pipeEdges);
            return;
        }
        // The two silhouettes, and no joint between the facets that face the view.
        Assert.Equal(new[] { "-0.05,1--0.05,1.5", "-0.05,2--0.05,2.5", "-0.05,2.8--0.05,3", "0.05,1-0.05,1.5",
                "0.05,2-0.05,2.5", "0.05,2.8-0.05,3" }.Order(StringComparer.Ordinal),
            pipeEdges.Where(edge => edge.ViewLineStyleId == 0).Select(EndsInFeet).Order(StringComparer.Ordinal));
        Assert.Equal(new[] { "-0.05,1.5--0.05,2", "0.05,1.5-0.05,2" }.Order(StringComparer.Ordinal),
            pipeEdges.Where(edge => edge.ViewLineStyleId == hiddenStyle).Select(EndsInFeet).Order(StringComparer.Ordinal));

        static BrFace Quarter(int quarter) => new()
        {
            Marker = 6 + quarter, SurfaceKind = SurfaceKind.Cylinder, Loops = [],
            Cylinder = new()
            {
                Radius = radius, Origin = [8, 0, 1], Axis = [0, 0, 1], Ref = [1, 0, 0], UScale = 1,
                AngleLo = quarter * Math.PI / 2, AngleHi = (quarter + 1) * Math.PI / 2, HeightLo = 0, HeightHi = 2,
            },
        };
    }

    [Fact]
    public void Collect_EndsTheMepHiddenLineGapWhereTheEdgeLeavesTheReachOfTheSideItCrosses()
    {
        const int lineStyle = 500, hiddenStyle = 71;
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, 4);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, 3);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 50);
        // The lower edge of the air terminal leaves the duct in front across a short side that rises 1 in 20: the
        // outside gap of 0.05 ft square to that side would stretch past the end of the edge along its line, but the
        // side ends 0.4 ft on and the gap with it, within 0.05 ft of its end.
        var cover = QuadWall(600, [[9, -3, 1.2], [9, 2, 1.2], [9, 3.4, 1.27], [9, 3.4, 2], [9, -3, 2]], [1, 0, 0],
            (int)BuiltInCategory.OST_DuctCurves);
        var terminal = QuadWall(601, [[8, 2, 1.25], [8, 4, 1.25], [8, 4, 1.75], [8, 2, 1.75]], [1, 0, 0],
            (int)BuiltInCategory.OST_DuctTerminal);
        var document = Document(view, cover, terminal);
        document.RawData.ViewHiddenLineModes = new Dictionary<int, int> { [view.Id] = 1 };
        document.RawData.MepHiddenLines = new(true, lineStyle, 0, 0.001, 0);
        document.RawData.GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
        {
            [hiddenStyle] = (lineStyle, -1, 1, 1, 0, 0),
        };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        var terminalEdges = content.Edges.Where(edge => edge.CategoryId == (int)BuiltInCategory.OST_DuctTerminal)
            .ToArray();
        Assert.Equal(new[] { "2,1.25-2,1.75", "2,1.25-3,1.25", "2,1.75-3.4,1.75" }.Order(),
            terminalEdges.Where(edge => edge.ViewLineStyleId == hiddenStyle).Select(EndsInFeet).Order());
        Assert.Equal(new[] { "3.445826,1.25-4,1.25", "3.45,1.75-4,1.75", "4,1.25-4,1.75" }.Order(),
            terminalEdges.Where(edge => edge.ViewLineStyleId == 0).Select(EndsInFeet).Order());
    }

    [Fact]
    public void Collect_KeepsEachMepHiddenLineGapWithinTheStretchItBelongsTo()
    {
        const int lineStyle = 500, hiddenStyle = 71;
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, 4);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, 3);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 50);
        // The duct in front ends 0.1 ft past a strip of wall over the lower edge of the air terminal, and another strip
        // stands 0.05 ft past that end. Gaps of 0.25 ft inside and outside the duct's outline stop at the strips: the
        // hidden line before the first strip and the visible line after the second keep their whole length.
        var cover = QuadWall(600, [[9, -3, 1], [9, 3.1, 1], [9, 3.1, 2], [9, -3, 2]], [1, 0, 0],
            (int)BuiltInCategory.OST_DuctCurves);
        var terminal = QuadWall(601, [[8, 2, 1.25], [8, 4, 1.25], [8, 4, 1.75], [8, 2, 1.75]], [1, 0, 0],
            (int)BuiltInCategory.OST_DuctTerminal);
        var first = QuadWall(602, [[9.5, 2.9, 1.1], [9.5, 3, 1.1], [9.5, 3, 1.4], [9.5, 2.9, 1.4]], [1, 0, 0]);
        var second = QuadWall(603, [[9.5, 3.15, 1.1], [9.5, 3.3, 1.1], [9.5, 3.3, 1.4], [9.5, 3.15, 1.4]], [1, 0, 0]);
        var document = Document(view, cover, terminal, first, second);
        document.RawData.ViewHiddenLineModes = new Dictionary<int, int> { [view.Id] = 1 };
        document.RawData.MepHiddenLines = new(true, lineStyle, 0.005, 0.005, 0);
        document.RawData.GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
        {
            [hiddenStyle] = (lineStyle, -1, 1, 1, 0, 0),
        };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        var terminalEdges = content.Edges.Where(edge => edge.CategoryId == (int)BuiltInCategory.OST_DuctTerminal)
            .ToArray();
        Assert.Equal(new[] { "2,1.25-2,1.75", "2,1.25-2.9,1.25", "2,1.75-2.85,1.75" }.Order(),
            terminalEdges.Where(edge => edge.ViewLineStyleId == hiddenStyle).Select(EndsInFeet).Order());
        Assert.Equal(new[] { "3.3,1.25-4,1.25", "3.35,1.75-4,1.75", "4,1.25-4,1.75" }.Order(),
            terminalEdges.Where(edge => edge.ViewLineStyleId == 0).Select(EndsInFeet).Order());
    }

    [Theory]
    [InlineData(true)]
    // Without hidden lines the air terminal hides the symbol whole.
    [InlineData(false)]
    public void Collect_DrawsTheDropSymbolOfADuctBehindAnAirTerminalAsAHiddenLine(bool drawHiddenLines)
    {
        const int lineStyle = 500, hiddenStyle = 71;
        const int drop = (int)BuiltInCategory.OST_DuctCurvesDrop;
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, 4);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, 3);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 50);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0],
            -8, -1, 8, 6, true) { FarClip = 5 };
        // The air terminal in front of the end of a duct that runs away from the view, as on a sidewall diffuser.
        var terminal = QuadWall(600, [[9.5, -2, 0.5], [9.5, 2, 0.5], [9.5, 2, 3.5], [9.5, -2, 3.5]], [1, 0, 0],
            (int)BuiltInCategory.OST_DuctTerminal);
        var duct = QuadWall(601, [[9, -1, 1], [9, 1, 1], [9, 1, 3], [9, -1, 3]], [1, 0, 0],
            (int)BuiltInCategory.OST_DuctCurves);
        duct.Geometry!.Faces[0].PlaneSurface = true;
        duct.MechanicalPlanStrokes = [new([9, 0, 2], [8, 0, 2], -1)];
        duct.SerializedConnectorGraph = [(0, 1, []), (1, 2, [])];
        duct.SerializedCurveSystemTypeId = 700;
        var systemType = new Element { Id = 700 };
        Add(systemType, BuiltInParameter.RBS_SYSTEM_RISEDROP_PARAM, StorageType.Integer, 2);
        var document = Document(view, terminal, duct, systemType,
            QuadWall(602, [[7, -3, 0], [7, 3, 0], [7, 3, 5], [7, -3, 5]], [1, 0, 0]));
        document.RawData.ViewHiddenLineModes = new Dictionary<int, int> { [view.Id] = 1 };
        document.RawData.MepHiddenLines = new(drawHiddenLines, lineStyle, 0, 0, 0);
        document.RawData.GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
        {
            [hiddenStyle] = (lineStyle, -1, 1, 1, 0, 0),
        };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        var marks = content.Edges.Where(edge => edge.CategoryId == drop).ToArray();
        if (!drawHiddenLines)
        {
            Assert.Empty(marks);
            return;
        }
        // The outline and the cross of the symbol, whole.
        Assert.All(marks, edge => Assert.Equal(hiddenStyle, edge.ViewLineStyleId));
        Assert.Equal(new[] { "-1,1--1,3", "-1,1-1,1", "-1,1-1,3", "-1,3-1,1", "-1,3-1,3", "1,1-1,3" }.Order(),
            marks.Select(EndsInFeet).Order());
    }

    [Fact]
    public void Collect_DrawsAsAHiddenLineOnlyWhatNothingButAnotherServiceHides()
    {
        const int lineStyle = 500, hiddenStyle = 71;
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, 4);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, 3);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 50);
        // A duct in front of an air terminal that reaches out beside it, and a body between them over the middle of the
        // terminal that reaches past the duct too.
        var duct = QuadWall(600, [[9, -3, 1], [9, 3, 1], [9, 3, 2], [9, -3, 2]], [1, 0, 0],
            (int)BuiltInCategory.OST_DuctCurves);
        var body = QuadWall(601, [[8.5, 2.5, 1], [8.5, 3.5, 1], [8.5, 3.5, 2], [8.5, 2.5, 2]], [1, 0, 0],
            (int)BuiltInCategory.OST_GenericModel);
        var terminal = QuadWall(602, [[8, 2, 1.25], [8, 4, 1.25], [8, 4, 1.75], [8, 2, 1.75]], [1, 0, 0],
            (int)BuiltInCategory.OST_DuctTerminal);
        var document = Document(view, duct, body, terminal);
        document.RawData.ViewHiddenLineModes = new Dictionary<int, int> { [view.Id] = 1 };
        document.RawData.MepHiddenLines = new(true, lineStyle, 0, 0, 0);
        document.RawData.GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
        {
            [hiddenStyle] = (lineStyle, -1, 1, 1, 0, 0),
        };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        string[] terminalEdges = [.. content.Edges.Where(edge => edge.CategoryId == terminal.CategoryId)
            .Select(edge => $"{EndsInFeet(edge)} {edge.ViewLineStyleId}").Order()];
        // Behind the duct alone a hidden line, behind the body nothing, beside both a visible line.
        Assert.Equal(
        [
            "2,1.25-2,1.75 71", "2,1.25-2.5,1.25 71", "2,1.75-2.5,1.75 71",
            "3.5,1.25-4,1.25 0", "3.5,1.75-4,1.75 0", "4,1.25-4,1.75 0",
        ], terminalEdges);
    }

    [Fact]
    public void Collect_ClipsTheHiddenLinesOfAServiceBehindAStair()
    {
        const int lineStyle = 500, hiddenStyle = 71;
        var view = SectionView(900, [0, 0, 0]);
        Add(view, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, 4);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        // A stair in front of one end of a duct and of the air terminal behind the duct.
        var tread = QuadWall(600, [[-1, 0, 0], [-1, 1, 0], [-1, 1, 3], [-1, 0, 3]], [1, 0, 0],
            (int)BuiltInCategory.OST_StairsTrisers);
        tread.Geometry!.Faces[0].PlaneSurface = true;
        var duct = QuadWall(601, [[-2, 0, 1], [-2, 4, 1], [-2, 4, 2], [-2, 0, 2]], [1, 0, 0],
            (int)BuiltInCategory.OST_DuctCurves);
        var terminal = QuadWall(602, [[-3, 0.5, 1.25], [-3, 3, 1.25], [-3, 3, 1.75], [-3, 0.5, 1.75]], [1, 0, 0],
            (int)BuiltInCategory.OST_DuctTerminal);
        var document = Document(view, tread, duct, terminal);
        document.RawData.ViewHiddenLineModes = new Dictionary<int, int> { [view.Id] = 1 };
        document.RawData.MepHiddenLines = new(true, lineStyle, 0, 0, 0);
        document.RawData.GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
        {
            [hiddenStyle] = (lineStyle, -1, 1, 1, 0, 0),
        };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        string[] hidden = [.. content.Edges.Where(edge => edge.CategoryId == terminal.CategoryId)
            .Select(edge => $"{EndsInFeet(edge)} {edge.ViewLineStyleId}").Order()];
        Assert.Equal(["1,1.25-3,1.25 71", "1,1.75-3,1.75 71", "3,1.25-3,1.75 71"], hidden);
    }

    [Fact]
    public void Collect_LeavesOutTheFacetEdgesThatAnotherServiceHidesAtTheirMiddle()
    {
        const int lineStyle = 500, hiddenStyle = 71;
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, 4);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, 3);
        var cover = QuadWall(600, [[9, -3, 1], [9, 3, 1], [9, 3, 2], [9, -3, 2]], [1, 0, 0],
            (int)BuiltInCategory.OST_DuctCurves);
        // A facet of a round pipe that reaches out beside the duct. Its edges are kept or hidden by what is in front
        // of their middle, so no piece of them is known to be hidden: none becomes a hidden line.
        var pipe = QuadWall(601, [[8, -1, 1.25], [8, 5, 1.25], [8, 5, 1.75], [8, -1, 1.75]], [1, 0, 0],
            (int)BuiltInCategory.OST_PipeCurves);
        var facet = Assert.Single(pipe.Geometry!.Faces);
        facet.PlaneSurface = false;
        facet.GeometryNode = 11;
        facet.MeshMarker = 1;
        var document = Document(view, cover, pipe);
        document.RawData.ViewHiddenLineModes = new Dictionary<int, int> { [view.Id] = 1 };
        document.RawData.MepHiddenLines = new(true, lineStyle, 0, 0, 0);
        document.RawData.GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
        {
            [hiddenStyle] = (lineStyle, -1, 1, 1, 0, 0),
        };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        string[] pipeEdges = [.. content.Edges.Where(edge => edge.CategoryId == (int)BuiltInCategory.OST_PipeCurves)
            .Select(edge => $"{EndsInFeet(edge)} {edge.ViewLineStyleId}").Order()];
        // The end beside the duct stays; the edges along the pipe, hidden at their middle, are left out.
        Assert.Equal(["5,1.25-5,1.75 0"], pipeEdges);
        Assert.DoesNotContain(content.Edges, edge => edge.ViewLineStyleId == hiddenStyle);
    }

    // An edge as its two ends in feet, the lower end first.
    private static string EndsInFeet(ElevationPrinter.CollectedEdge edge)
    {
        var ends = new[] { (edge.X1, edge.Y1), (edge.X2, edge.Y2) }
            .Select(end => (X: Math.Round(end.Item1 / FeetToMillimetres, 6), Y: Math.Round(end.Item2 / FeetToMillimetres, 6)))
            .Order().ToArray();
        return FormattableString.Invariant($"{ends[0].X},{ends[0].Y}-{ends[1].X},{ends[1].Y}");
    }

    [Theory]
    [InlineData(true, -1, -1, true)]
    [InlineData(false, -1, -1, false)]
    [InlineData(true, 800, -1, false)]
    [InlineData(true, -1, 800, false)]
    public void DrawContent_PrintsDefaultServiceShadeOnlyWithoutAssignedMaterials(
        bool ambientLighting, int categoryMaterial, int faceMaterial, bool shade)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, 8);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, 1);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0],
            -8, -1, 8, 6, true) { FarClip = 5 };
        const int category = (int)BuiltInCategory.OST_ElectricalEquipment;
        var equipment = QuadWall(600, [[9, -5, 0], [9, -1, 0], [9, -1, 4], [9, -5, 4]], [1, 0, 0], category);
        var face = equipment.Geometry!.Faces[0];
        face.PlaneSurface = true;
        face.RenderStyleId = faceMaterial;
        var document = Document(view, equipment);
        document.RawData.ShadedVerticalViewKinds = new Dictionary<int, int> { [view.Id] = 2 };
        if (ambientLighting) document.RawData.ShadedVerticalViewsWithAmbientLighting = new HashSet<int> { view.Id };
        document.RawData.GraphicsStyles = new Dictionary<int, (int, int)> { [70] = (categoryMaterial, category) };
        document.RawData.GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
        {
            [70] = (category, -1, 1, 1, 0, -3000010),
        };

        var content = ElevationPrinter.Collect(document, "east", planeView: view)!;
        var page = new PdfDocument().AddPage(PdfPageSize.A1.Landscape);
        ElevationPrinter.DrawContent(page, content, 50, 10, 10, document: document);

        Assert.Equal(shade ? 0.7726 : (double?)null,
            content.FaceFills?.GetValueOrDefault(Assert.Single(content.Faces).Points));
        Assert.Equal(shade, page.Content.Contains("0.7726 0.7726 0.7726 rg\n", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    public void DrawContent_UsesSavedWallPatternPlacementAndOpeningsInShadedElectricalElevation(
        bool showPatterns, bool materialMatches, bool printsPattern)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, 8);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, 1);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 50);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0],
            -8, -1, 8, 6, true) { FarClip = 5 };
        var wall = QuadWall(600, [[9, -5, 0], [9, -1, 0], [9, -1, 4], [9, -5, 4]], [1, 0, 0]);
        var face = wall.Geometry!.Faces[0];
        face.PlaneSurface = true;
        face.RenderStyleId = 700;
        face.ModelPattern = new(800, [9, -2, 0.75], [0, 1, 0], [0, 0, 1], Color: 255);
        face.InnerVertices = [[[9, -4, 1], [9, -4, 3], [9, -2, 3], [9, -2, 1]]];

        var document = Document(view, wall);
        document.RawData.ShadedVerticalViewKinds = new Dictionary<int, int> { [view.Id] = 2 };
        if (showPatterns) document.RawData.ShadedVerticalViewsWithSurfacePatterns = new HashSet<int> { view.Id };
        document.RawData.MaterialPatterns = new Dictionary<int, (int, int, int?)>
        {
            [700] = (-1, materialMatches ? 800 : 801, 255),
        };
        document.RawData.FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
        {
            [800] = ("Boards", [new(0, 0, 0, 0, 0.5, [], Target: 1)]),
        };

        var content = ElevationPrinter.Collect(document, "east", planeView: view)!;
        var page = new PdfDocument().AddPage(PdfPageSize.A1.Landscape);
        ElevationPrinter.DrawContent(page, content, 50, 10, 10, document: document);

        Assert.Equal(printsPattern, page.Content.Contains("1 0.6667 0.6667 rg\n", StringComparison.Ordinal));
        if (printsPattern)
        {
            var hatch = Assert.Single(content.ModelHatches!).Value;
            Assert.Single(hatch.Holes);
            var grid = Assert.Single(hatch.Grids);
            Assert.Equal(FeetToMillimetres / 2, grid.Spacing, 6);
            Assert.Equal(0.75 * FeetToMillimetres, grid.Y, 6);
        }
        else
        {
            Assert.Null(content.ModelHatches);
        }
    }

    [Theory]
    [InlineData(false, false, false, false, false, true)]
    [InlineData(true, false, false, false, false, true)]
    [InlineData(false, false, false, false, true, true)]
    [InlineData(false, true, false, false, false, false)]
    [InlineData(false, false, true, false, false, false)]
    [InlineData(false, false, false, true, false, false)]
    public void DrawContent_PrintsVisibleZoneAtSlabCentersAndFreeLimits(bool freeTop, bool hidden,
        bool otherPhase, bool sideVisible, bool hideSlabs, bool visible)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, 8);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 50);
        Add(view, BuiltInParameter.VIEW_PHASE, StorageType.ElementId, 50);
        var crop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -3, -1, 3, 12, true);
        view.ViewCrop = crop;

        var zone = new Element { Id = 600, CategoryId = (int)BuiltInCategory.OST_HVAC_Zones, SerializedZoneIsDefault = false };
        Add(zone, BuiltInParameter.ZONE_PHASE_ID, StorageType.ElementId, otherPhase ? 51 : 50);
        var space = new Element
        {
            Id = 601, CategoryId = (int)BuiltInCategory.OST_MEPSpaces, SerializedSpaceZoneId = zone.Id,
            SerializedSpaceBoundary = ZoneBox(1, 9, sideVisible ? -2 : -4, sideVisible ? 2 : 4),
        };
        var upperLevel = ProjectLevel(602, "Upper limit", 9);
        Add(space, BuiltInParameter.ROOM_UPPER_LEVEL, StorageType.ElementId, upperLevel.Id);
        Add(space, BuiltInParameter.ROOM_UPPER_OFFSET, StorageType.Double, 0d);
        var below = Slab(610, 0, 1);
        var document = freeTop
            ? Document(view, zone, space, upperLevel, below)
            : Document(view, zone, space, upperLevel, below, Slab(611, 9, 11));
        const int boundary = (int)BuiltInCategory.OST_HVAC_Zones_Boundary;
        document.RawData.UnshadedHiddenLineViews = new HashSet<int> { view.Id };
        document.RawData.GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
        {
            [700] = (boundary, -1, 1, 1, 0, -3000010),
        };
        document.RawData.PenWidthTable = (new Dictionary<int, double[]> { [50] = [2.5 / 864d] }, []);
        if (hidden) document.RawData.ViewHiddenCategories = new Dictionary<int, HashSet<int>> { [view.Id] = [boundary] };
        if (hideSlabs) document.RawData.ViewHiddenElements = new Dictionary<int, HashSet<int>> { [view.Id] = [610, 611] };

        var window = SheetComposer.CropContentRect(crop);
        var content = ElevationPrinter.Collect(document, "section", planeView: view, isDetail: true,
            cropWindow: window, viewportScale: 50)!;
        if (!visible)
        {
            Assert.Null(content.ZoneBoundaries);
            return;
        }

        var lines = Assert.IsType<ElevationPrinter.ZoneSectionLines>(content.ZoneBoundaries);
        Assert.Collection(lines.Lines,
            line => Assert.Equal((window.X0, 0.5 * FeetToMillimetres, window.X1, 0.5 * FeetToMillimetres), line),
            line => Assert.Equal((window.X0, (freeTop ? 9 : 10) * FeetToMillimetres,
                window.X1, (freeTop ? 9 : 10) * FeetToMillimetres), line));
        var pdf = new PdfDocument();
        var page = pdf.AddPage(PdfPageSize.A1.Landscape);
        ElevationPrinter.DrawContent(page, content, 50, 10, 10, 0.82, document, window, unshadedHiddenLine: true);
        Assert.Equal(2, CountOccurrences(page.Content, "1 J\n2.5 w\n0 G\n0 0 0 RG"));

        static Element Slab(int id, double bottom, double top)
        {
            var slab = new Element
            {
                Id = id, CategoryId = (int)BuiltInCategory.OST_Floors,
                BoundingBox = [8, -5, bottom, 12, 5, top], Geometry = ZoneBox(bottom, top, -5, 5),
            };
            Add(slab, BuiltInParameter.WALL_ATTR_ROOM_BOUNDING, StorageType.Integer, 1);
            return slab;
        }

    }

    [Theory]
    [InlineData(false, 5, false, false)]
    [InlineData(true, 5, false, false)]
    [InlineData(false, 3, false, false)]
    [InlineData(false, 0.125, false, false)]
    [InlineData(false, 5, true, false)]
    [InlineData(false, 5, false, true)]
    public void Collect_ShadedElectricalViewUsesJoinedZonePerimeters(
        bool lowerAtLevel, double cropRight, bool hiddenZone, bool section)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, 8);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, section ? 3 : 1);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 50);
        Add(view, BuiltInParameter.VIEW_PHASE, StorageType.ElementId, 50);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0],
            -5, -1, cropRight, 6, true) { FarClip = 5 };
        var zone = new Element { Id = 600, CategoryId = (int)BuiltInCategory.OST_HVAC_Zones, SerializedZoneIsDefault = false };
        Add(zone, BuiltInParameter.ZONE_PHASE_ID, StorageType.ElementId, 50);
        var level = ProjectLevel(601, "Level", lowerAtLevel ? 1 : 0);
        var document = Document(view, zone, level, Space(610, -4, -0.25), Space(611, 0.25, 4),
            Bounder(620, BuiltInCategory.OST_Walls, 0, 5.5, -4.5, -4),
            Bounder(621, BuiltInCategory.OST_Walls, 0, 5.5, -0.25, 0.25),
            Bounder(622, BuiltInCategory.OST_Walls, 0, 5.5, 4, 4.5),
            Bounder(623, BuiltInCategory.OST_Floors, 0, 1, -5, 5),
            Bounder(624, BuiltInCategory.OST_Ceilings, 5, 5.5, -5, 5));
        const int boundary = (int)BuiltInCategory.OST_HVAC_Zones_Boundary;
        document.RawData.ShadedVerticalViewKinds = new Dictionary<int, int> { [view.Id] = section ? 0 : 2 };
        document.RawData.GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
        {
            [700] = (boundary, -1, 1, 1, 0, -3000010),
        };
        document.RawData.PenWidthTable = (new Dictionary<int, double[]> { [50] = [2.5 / 864d] }, []);
        document.RawData.ViewHiddenElements = new Dictionary<int, HashSet<int>>
            { [view.Id] = hiddenZone ? [zone.Id, 623, 624] : [623, 624] };

        var content = ElevationPrinter.Collect(document, section ? "section" : "east", planeView: view)!;
        if (hiddenZone)
        {
            Assert.Null(content.ZoneBoundaries);
            return;
        }

        var lines = Assert.IsType<ElevationPrinter.ZoneSectionLines>(content.ZoneBoundaries);
        Assert.Equal(2.5 * 25.4 / 72, lines.Pen, 8);
        double bottom = lowerAtLevel ? 1 : 0.5;
        const double top = 5.25, left = -4.25;
        double right = Math.Min(cropRight, 4.25);
        var expected = new List<(long, long, long, long)>
        {
            Key(left, bottom, 0, bottom), Key(0, bottom, right, bottom),
            Key(left, top, 0, top), Key(0, top, right, top),
            Key(left, bottom, left, top),
        };
        if (right == 4.25) expected.Add(Key(right, bottom, right, top));
        Assert.Equal(expected.Order(), lines.Lines.Select(line =>
            ElevationPrinter.ProjectedEdgeKey(line.X0, line.Y0, line.X1, line.Y1)).Order());

        static (long, long, long, long) Key(double ax, double ay, double bx, double by) =>
            ElevationPrinter.ProjectedEdgeKey(ax * FeetToMillimetres, ay * FeetToMillimetres,
                bx * FeetToMillimetres, by * FeetToMillimetres);

        Element Space(int id, double left, double right)
        {
            var space = new Element
            {
                Id = id, CategoryId = (int)BuiltInCategory.OST_MEPSpaces, SerializedSpaceZoneId = zone.Id,
                SerializedSpaceBoundary = ZoneBox(1, 5, left, right),
            };
            Add(space, BuiltInParameter.ROOM_LEVEL_ID, StorageType.ElementId, level.Id);
            Add(space, BuiltInParameter.ROOM_LOWER_OFFSET, StorageType.Double, 0d);
            return space;
        }

        static Element Bounder(int id, BuiltInCategory category, double bottom, double top, double left, double right)
        {
            var element = new Element { Id = id, CategoryId = (int)category, Geometry = ZoneBox(bottom, top, left, right) };
            Add(element, BuiltInParameter.WALL_ATTR_ROOM_BOUNDING, StorageType.Integer, 1);
            return element;
        }
    }

    [Theory]
    [InlineData(false, 2.25)]
    [InlineData(true, 2)]
    public void Collect_FineElectricalSectionFollowsTheSteppedSpaceBoundary(bool ambiguousWall, double right)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, 8);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, 3);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 50);
        Add(view, BuiltInParameter.VIEW_PHASE, StorageType.ElementId, 50);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0],
            -5, -1, 5, 7, true) { FarClip = 5 };

        var zone = new Element { Id = 600, CategoryId = (int)BuiltInCategory.OST_HVAC_Zones, SerializedZoneIsDefault = false };
        Add(zone, BuiltInParameter.ZONE_PHASE_ID, StorageType.ElementId, 50);
        var level = ProjectLevel(601, "Level", 1);
        (double X, double Y)[] section = [(-4, 1), (-3, 1), (-3, 2), (2, 2), (2, 5), (-4, 5)];
        var space = new Element
        {
            Id = 602, CategoryId = (int)BuiltInCategory.OST_MEPSpaces, SerializedSpaceZoneId = zone.Id,
            SerializedSpaceBoundary = new GeometryData
            {
                Faces = section.Zip(section.Skip(1).Append(section[0]), (a, b) => new GeoFace
                {
                    OuterVertices = [[8, a.X, a.Y], [12, a.X, a.Y], [12, b.X, b.Y], [8, b.X, b.Y]],
                    Normal = [0, b.Y - a.Y, a.X - b.X], PlaneSurface = true,
                }).ToList(),
            },
        };
        Add(space, BuiltInParameter.ROOM_LEVEL_ID, StorageType.ElementId, level.Id);
        Add(space, BuiltInParameter.ROOM_LOWER_OFFSET, StorageType.Double, 0d);

        var elements = new List<Element>
        {
            view, zone, level, space,
            Bounder(610, BuiltInCategory.OST_Floors, 0, 1, -4, -3),
            Bounder(611, BuiltInCategory.OST_Floors, 1, 2, -3, 2),
            Bounder(612, BuiltInCategory.OST_Ceilings, 5, 5.5, -4, 2),
            Bounder(613, BuiltInCategory.OST_Walls, 4, 6, 2, 2.5),
        };
        if (ambiguousWall) elements.Add(Bounder(614, BuiltInCategory.OST_Walls, 3, 4, 2, 3));
        var document = Document(elements.ToArray());
        document.RawData.ShadedVerticalViewKinds = new Dictionary<int, int> { [view.Id] = 0 };
        document.RawData.GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
        {
            [700] = ((int)BuiltInCategory.OST_HVAC_Zones_Boundary, -1, 1, 1, 0, -3000010),
        };
        document.RawData.PenWidthTable = (new Dictionary<int, double[]> { [50] = [2.5 / 864d] }, []);

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;
        var lines = Assert.IsType<ElevationPrinter.ZoneSectionLines>(content.ZoneBoundaries);
        (double X, double Y)[] expected = [(-4, 1), (-3, 1), (-3, 1.5), (right, 1.5), (right, 5.25), (-4, 5.25)];
        Assert.Equal(expected.Zip(expected.Skip(1).Append(expected[0]), Key).Order(),
            lines.Lines.Select(line => ElevationPrinter.ProjectedEdgeKey(line.X0, line.Y0, line.X1, line.Y1)).Order());

        static (long, long, long, long) Key((double X, double Y) a, (double X, double Y) b) =>
            ElevationPrinter.ProjectedEdgeKey(a.X * FeetToMillimetres, a.Y * FeetToMillimetres,
                b.X * FeetToMillimetres, b.Y * FeetToMillimetres);

        static Element Bounder(int id, BuiltInCategory category, double bottom, double top, double left, double right)
        {
            var element = new Element { Id = id, CategoryId = (int)category, Geometry = ZoneBox(bottom, top, left, right) };
            Add(element, BuiltInParameter.WALL_ATTR_ROOM_BOUNDING, StorageType.Integer, 1);
            return element;
        }
    }

    [Theory]
    [InlineData(true, 4, true)]
    [InlineData(false, 4, true)]
    [InlineData(true, 1, false)]
    [InlineData(false, 1, false)]
    public void Collect_HidesWhatStandsBehindACutSlabWithAnOpeningInAnEngineeringSection(bool detail, int discipline,
        bool hidden)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, 3);
        Add(view, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, discipline);
        var crop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -3, -3, 3, 3, true);
        view.ViewCrop = crop;
        var slab = new Element
        {
            Id = 901, CategoryId = (int)BuiltInCategory.OST_Floors,
            Geometry = ZoneBox(-1, 0, -2, 2), BoundingBox = [8, -2, -1, 12, 2, 0],
        };
        // An opening behind the section plane, clear of the cut.
        slab.Geometry.Faces[0].InnerVertices = [[[8.5, -0.5, -1], [8.5, 0.5, -1], [9.5, 0.5, -1], [9.5, -0.5, -1]]];
        slab.Geometry.Faces[1].InnerVertices = [[[8.5, -0.5, 0], [9.5, -0.5, 0], [9.5, 0.5, 0], [8.5, 0.5, 0]]];
        // A post standing on the slab behind the cut, its foot let into it.
        var post = QuadWall(902, [[9, 1, -0.5], [9, 1.5, -0.5], [9, 1.5, 1], [9, 1, 1]], [1, 0, 0],
            (int)BuiltInCategory.OST_StairsRailing);
        var document = Document(view, slab, post);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        document.RawData.UnshadedHiddenLineViews = new HashSet<int> { view.Id };

        var content = ElevationPrinter.Collect(document, "section", planeView: view, isDetail: detail,
            cropWindow: detail ? SheetComposer.CropContentRect(crop) : null, viewportScale: 50)!;

        var edges = content.Edges.Where(edge => edge.CategoryId == (int)BuiltInCategory.OST_StairsRailing).ToList();
        Assert.NotEmpty(edges);
        Assert.Equal(hidden ? 0 : -0.5 * FeetToMillimetres, edges.Min(edge => Math.Min(edge.Y1, edge.Y2)), 6);
    }

    private static GeometryData ZoneBox(double bottom, double top, double a, double b)
    {
        return new GeometryData { Faces =
        [
            Face([[8, a,bottom],[12, a,bottom],[12, b,bottom],[8, b,bottom]], [0, 0,-1]),
            Face([[8, a,top],[8, b,top],[12, b,top],[12, a,top]], [0, 0,1]),
            Face([[8, a,bottom],[8, a,top],[12, a,top],[12, a,bottom]], [0, -1, 0]),
            Face([[8, b,bottom],[12, b,bottom],[12, b,top],[8, b,top]], [0, 1,0]),
            Face([[8, a,bottom],[8, b,bottom],[8, b,top],[8, a,top]], [-1, 0,0]),
            Face([[12, a,bottom],[12, a,top],[12, b,top],[12, b,bottom]], [1, 0,0]),
        ] };

        static GeoFace Face(List<double[]> vertices, double[] normal) =>
            new() { OuterVertices = vertices, Normal = normal, PlaneSurface = true };
    }

    [Theory]
    [InlineData(50, 3)]
    [InlineData(50, 3, true)]
    [InlineData(100, 3)]
    [InlineData(200, 1)]
    public void Collect_CroppedSectionUsesModelLevelIntersectionsAndTypeStyle(int scale, int detailLevel,
        bool annotationCrop = false)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, scale);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, detailLevel);
        view.ViewAnnotationCropActive = annotationCrop;
        if (annotationCrop) view.ViewAnnotationCrop = (0.1, 0.35, 0.1, 0.1);
        var crop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -5, -1, 5, 5, true);
        view.ViewCrop = crop;
        var wall = QuadWall(600, [[9, -4, 0], [9, 4, 0], [9, 4, 4], [9, -4, 4]], [1, 0, 0]);
        var level = MakeLevel(601, 1, 0);
        var behind = MakeLevel(602, 2, 14);
        var above = MakeLevel(603, 7, 0);
        var type = new Element { Id = 100 };
        Add(type, BuiltInParameter.DATUM_BUBBLE_END_1, StorageType.Integer, 0);
        Add(type, BuiltInParameter.DATUM_BUBBLE_END_2, StorageType.Integer, 1);
        var symbol = new Element
        {
            Id = 110, FamilyName = "M_Level Head - Circle", BoundingBox = [0, -0.01, 0, 0.02, 0.01, 0],
        };
        var document = Document(view, wall, level, behind, above, type, symbol);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        document.RawData.DatumHeads = new Dictionary<int, TfBlockDeserializer.DatumHead>
        {
            [100] = new(110, -1, LevelLineCategory: 200),
        };
        document.RawData.GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
        {
            [201] = (200, -1, 1, 1, 255, 202),
        };
        document.RawData.LinePatterns = new Dictionary<int, (string, List<(double, int)>)>
        {
            [202] = ("Level dash", [(4d / 864, 0), (3d / 864, 1), (6d / 864, 0), (3d / 864, 1)]),
        };
        document.RawData.PenWidthTable = (new Dictionary<int, double[]>(), [0.2 / FeetToMillimetres]);

        var bounds = SheetComposer.CropContentRect(crop);
        bool detail = scale == 50;
        var content = ElevationPrinter.Collect(document, "section", planeView: view, isDetail: detail,
            cropWindow: detail ? bounds : null, viewportScale: scale)!;
        Assert.Equal("Level 601", Assert.Single(content.Levels).Label);
        var line = Assert.Single(content.NativeLevels!).Value;
        double left = (detail ? -5 - scale * ElevationPrinter.ModelCropDatumMarginFeetOnPaper : -30) * FeetToMillimetres;
        Assert.Equal(left, line.Left, 6);
        Assert.Equal(4 * FeetToMillimetres, line.HeadX, 6);
        Assert.Equal(200, line.LineCategory);

        var pdf = new PdfDocument();
        var page = pdf.AddPage(PdfPageSize.A1.Landscape);
        ElevationPrinter.DrawNativeDatums(page, content, scale, 10, 10, document, bounds);
        Assert.Contains("1 J\n0.5669 w\n0 G\n1 0 0 RG", page.Content);

        static Element MakeLevel(int id, double elevation, double firstU)
        {
            var level = Level(id, $"Level {id}", elevation, "Level");
            level.TypeId = 100;
            level.LevelPlane = new GridPlaneData([firstU, -30, 15, 4], [0, 0, elevation], [1, 0, 0], [0, 1, 0]);
            return level;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Collect_UsesSharedModelExtentLevelHeadsWhenSavedLeadersAgree(bool agree)
    {
        var view = SectionView(900, [10, 0, 0]);
        var wall = QuadWall(600, [[9, 196, 0], [9, 204, 0], [9, 204, 4], [9, 196, 4]], [1, 0, 0]);
        var upper = DatumLevel(601, "Upper", 3, [-4, -4, 4, 4]);
        var lower = DatumLevel(602, "Lower", 1, [-4, -4, 4, 4]);
        var straight = DatumLevel(603, "Straight", 0, [-4, -4, 4, 4]);
        var unrelated = DatumLevel(604, "Other extent", -1, [-4, -4, 4, 6]);
        foreach (var level in new[] { upper, lower, straight, unrelated }) level.TypeId = 100;
        var head = new Element
        {
            Id = 110, FamilyName = "M_Level Head - Circle", BoundingBox = [0, -0.01, 0, 0.02, 0.01, 0],
        };
        var doc = Document(view, wall, upper, lower, straight, unrelated, head);
        doc.RawData.DatumHeads = new Dictionary<int, TfBlockDeserializer.DatumHead> { [100] = new(110, -1) };
        doc.RawData.DatumExtents = new Dictionary<int, TfBlockDeserializer.ViewDatumExtents>
        {
            [view.Id] = new(view.Id, [-1, 0, 0], new()
            {
                [upper.Id] = new(0, 0, 0, new([10, 201, 3], [10, 202, 4], [10, 203, 4]), -4, 4),
                [lower.Id] = new(0, 0, 0, new([10, 201, 1], [10, 202, 2], [10, agree ? 203 : 202, 2]), -4, 4),
            }),
        };

        var content = ElevationPrinter.Collect(doc, "east", planeView: view)!;
        var lines = content.NativeLevels!;
        Assert.Equal(203 * FeetToMillimetres, lines[3 * FeetToMillimetres].HeadX, 6);
        Assert.Equal(4 * FeetToMillimetres, lines[3 * FeetToMillimetres].HeadY, 6);
        Assert.Contains(FeetToMillimetres, lines.Keys);
        Assert.DoesNotContain(-FeetToMillimetres, lines.Keys);
        Assert.Equal(agree, lines.ContainsKey(0));
        if (agree) Assert.Equal(203 * FeetToMillimetres, lines[0].HeadX, 6);
    }

    [Fact]
    public void SectionWallPaint_UsesTheRoofPlaneAtThePointOfOverlap()
    {
        var visibility = new ElevationPrinter.ElevationShadows.WallPaintVisibility(
            [1, 0, 0], [0, 0, 1], [0, 1, 0]);
        List<(double X, double Y)> roof = [(0, 0), (10, 0), (10, 10), (0, 10)];
        List<(double X, double Y)> wall = [.. roof];
        double n = Math.Sqrt(5);
        visibility.Add(roof, new GeoFace { Normal = [0, -1 / n, 2 / n] },
            roof.Select(point => new[] { point.X, 2 * point.Y - 10, point.Y }).ToList(),
            0, 0, null, oblique: true, roofCover: true);
        visibility.Add(wall, new GeoFace { Normal = [0, -1, 0] },
            wall.Select(point => new[] { point.X, -1, point.Y }).ToList(),
            -1, 1, null, oblique: false);

        var visible = visibility.ClippedFaces()![wall];

        Assert.InRange(visible.SelectMany(ring => ring).Min(point => point.Y), 4.49, 4.51);
        Assert.Equal(10, visible.SelectMany(ring => ring).Max(point => point.Y), 6);
    }

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void DrawNativeDatums_UsesTheGridHeadLabelSizeAndBackground(bool opaque)
    {
        var font = PdfFonts.TryFind(out _) ?? throw new SkipException("No TrueType font was found on this machine.");
        const int symbol = 10, style = 20;
        var doc = Document();
        doc.RawData.TitleBlockLabels = new Dictionary<int, IReadOnlyList<TfBlockDeserializer.TitleBlockLabel>>
        {
            [symbol] = [new(0, 0, 0, 0, 1, 1, 0, 0.0234375, 0.06, style, 0x2481,
                (int)BuiltInParameter.DATUM_TEXT, "", "")],
        };
        doc.RawData.TitleBlockCapHeightsFeet = new Dictionary<int, double>
        {
            [style] = 18d / 864 * font.CapHeight / font.UnitsPerEm,
        };
        doc.RawData.OpaqueSymbolLabelStyles = opaque ? new HashSet<int> { style } : new HashSet<int>();
        var content = new ElevationPrinter.ElevationContent([], [], [(0, "A")], [], [],
            0, -500, 500, 500, NativeGrids: new Dictionary<double, ElevationPrinter.NativeGridLine>
            {
                [0] = new(0, 500, 4, SymbolId: symbol),
            });
        var page = new PdfDocument { Font = font }.AddPage(PdfPageSize.A1.Landscape);

        ElevationPrinter.DrawNativeDatums(page, content, 100, 60, 50, doc, null);

        Assert.Equal(opaque ? 1 : 0, CountOccurrences(page.Content, " 20.25 re f\n"));
        Assert.Contains("BT /F2 18 Tf", page.Content, StringComparison.Ordinal);
        Assert.Contains("h S", page.Content, StringComparison.Ordinal);
    }

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void DrawNativeDatums_UsesSavedLevelLabelStyleAndMaskHeight(bool opaque)
    {
        var font = PdfFonts.TryFind(out _) ?? throw new SkipException("No TrueType font was found on this machine.");
        var doc = Document();
        doc.RawData.TitleBlockLabels = new Dictionary<int, IReadOnlyList<TfBlockDeserializer.TitleBlockLabel>>
        {
            [10] =
            [
                new(-0.012, 0.003, 0, 0, 1, 1, 0, 0.015625, 0.28, 20, 0x900,
                    (int)BuiltInParameter.DATUM_TEXT, "", ""),
                new(-0.012, -0.004, 0, 0, 1, 1, 0, 0.015625, 0.28, 20, 0x300,
                    (int)BuiltInParameter.LEVEL_ELEV, "", ""),
            ],
        };
        doc.RawData.TitleBlockCapHeightsFeet = new Dictionary<int, double> { [20] = 0.009842519685039368 };
        doc.RawData.OpaqueSymbolLabelStyles = opaque ? new HashSet<int> { 20 } : new HashSet<int>();
        doc.RawData.RegularArialSymbolLabelStyles = new HashSet<int> { 20 };
        var content = new ElevationPrinter.ElevationContent([], [(0, "Level 1", 0, 500)], [], [], [],
            0, -500, 500, 500, NativeLevels: new Dictionary<double, ElevationPrinter.NativeLevelLine>
            {
                [0] = new(0, 500, 0, 500, 4, null, SymbolId: 10),
            });
        var pdf = new PdfDocument { Font = font };
        var page = pdf.AddPage(PdfPageSize.A1.Landscape);
        ElevationPrinter.DrawNativeDatums(page, content, 100, 60, 50, doc, null);

        Assert.Equal(opaque ? 2 : 0, CountOccurrences(page.Content, " 13.5 re f\n"));
        Assert.Equal(2, CountOccurrences(page.Content, "BT /F2 "));
        if (opaque && font.HasArialMetrics)
        {
            Assert.Contains(" 39 13.5 re f\n", page.Content);
            Assert.Contains(" 6.75 13.5 re f\n", page.Content);
        }
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, null)]
    [InlineData(true, 0x9ba8ad)]
    public void DrawContent_ClipsSiteContextBeforeTheAnnotationStrip(bool gradient, int? groundColor)
    {
        var content = new ElevationPrinter.ElevationContent([], [], [],
            [([(-100, 0), (1200, 0), (1200, 500), (-100, 500)], 0, true)], [], 0, -1000, 1000, 1000,
            SkyGradient: gradient ? (0x0000ff, 0xffffff, groundColor) : null);
        var pdf = new PdfDocument();
        var page = pdf.AddPage(PdfPageSize.A1.Landscape);

        ElevationPrinter.DrawContent(page, content, 100, 10, 0, clipRect: (0, -1000, 1000, 1000));
        string commands = PdfTestContent.Read(pdf);

        Assert.Contains("56.6929", commands);
        Assert.DoesNotContain("62.3622", commands);
        if (gradient)
        {
            Assert.Contains("/ShadingType 2 /ColorSpace /DeviceRGB /Coords [0 28.3465 0 56.6929]", commands);
            Assert.Contains("/C0 [1 1 1] /C1 [1 0 0]", commands);
            const string ground = "0.6784 0.6588 0.6078 rg\n";
            if (groundColor.HasValue)
            {
                Assert.Contains("/Sh0 sh\nQ\n" + ground, commands);
                Assert.Contains("28.3465 28.3465 l h f\n1 1 1 rg\n", commands);
            }
            else
            {
                Assert.Contains("/Sh0 sh\nQ\n1 1 1 rg\n", commands);
                Assert.DoesNotContain(ground, commands);
            }
        }
        else
            Assert.DoesNotContain("/Shading", commands);
    }

    [Theory]
    [InlineData(BuiltInCategory.OST_Windows, 600, 2, false, true)]
    [InlineData(BuiltInCategory.OST_Doors, 600, 2, false, true)]
    [InlineData(BuiltInCategory.OST_Windows, 600, 1, true, false)]
    [InlineData(BuiltInCategory.OST_Windows, -1, 1, false, false)]
    [InlineData(BuiltInCategory.OST_Windows, null, 1, false, false)]
    public void Collect_OnlyTheStoredHostWallLetsTheInsertShowThrough(
        BuiltInCategory category, int? hostId, double depth, bool foregroundWall, bool visible)
    {
        var host = WallWithFace(600);
        var insert = QuadWall(601, [[1, depth, 1], [2, depth, 1], [2, depth, 2], [1, depth, 2]],
            [0, 1, 0], (int)category);
        insert.SerializedHostId = hostId;
        insert.HostId = host.Id;
        var document = foregroundWall
            ? Document(host, insert, QuadWall(602, [[0, -0.25, 0], [4, -0.25, 0], [4, -0.25, 3], [0, -0.25, 3]], [0, 1, 0]))
            : Document(host, insert);

        var content = ElevationPrinter.Collect(document, "south")!;

        Assert.Equal(visible ? 4 : 0, content.Edges.Count(edge => edge.CategoryId == (int)category));
    }

    [Theory]
    [InlineData(true, 0, 2)]
    [InlineData(false, 0, 1)]
    [InlineData(true, 2, 1)]
    public void Collect_OverviewElevationClipsWindowAtTheEndOfItsHostWall(bool acrossWall, double wallDepth,
        double visibleBottom)
    {
        var host = QuadWall(600, [[0, wallDepth, 0], [4, wallDepth, 0], [4, wallDepth, 2], [0, wallDepth, 2]],
            [0, -1, 0]);
        host.Geometry!.Faces[0].PlaneSurface = true;
        host.Location = new LocationCurve { CurveType = "Line", Direction = acrossWall ? [0, 1, 0] : [1, 0, 0] };
        var window = QuadWall(601, [[1, 1, 1], [2, 1, 1], [2, 1, 3], [1, 1, 3]],
            [0, -1, 0], (int)BuiltInCategory.OST_Windows);
        window.SerializedHostId = host.Id;
        var view = ElevationView(900, "South", 100);
        view.ViewOrigin = [0, -5, 0];
        view.ViewHorizontalDirection = [1, 0, 0];
        view.ViewVerticalDirection = [0, 0, 1];
        view.ViewDirection = [0, 1, 0];

        var content = ElevationPrinter.Collect(Document(host, window, view), "south", planeView: view)!;

        var edge = Assert.Single(content.Edges, edge => edge.CategoryId == window.CategoryId
            && Math.Abs(edge.X1 - FeetToMillimetres) < 1e-6 && Math.Abs(edge.X2 - FeetToMillimetres) < 1e-6);
        Assert.Equal(visibleBottom * FeetToMillimetres, Math.Min(edge.Y1, edge.Y2), 6);
        Assert.Equal(3 * FeetToMillimetres, Math.Max(edge.Y1, edge.Y2), 6);
    }

    [Theory]
    [InlineData(9, true, 2)]
    [InlineData(7, true, 1)]
    [InlineData(9, false, 1)]
    public void Collect_OverviewSectionClipsProjectedDoorAtTheEndOfItsHostWall(double wallDepth,
        bool transverse, double visibleBottom)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        var host = QuadWall(600, [[wallDepth, 0, 0], [wallDepth, 4, 0], [wallDepth, 4, 2], [wallDepth, 0, 2]],
            [1, 0, 0]);
        host.Geometry!.Faces[0].PlaneSurface = true;
        host.Location = new LocationCurve { CurveType = "Line", Direction = transverse ? [1, 0, 0] : [0, 1, 0] };
        var door = QuadWall(601, [[8, 1, 1], [8, 2, 1], [8, 2, 3], [8, 1, 3]],
            [1, 0, 0], (int)BuiltInCategory.OST_Doors);
        door.SerializedHostId = host.Id;
        var document = Document(view, host, door);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        var edge = Assert.Single(content.Edges, edge => edge.CategoryId == door.CategoryId
            && Math.Abs(edge.X1 - FeetToMillimetres) < 1e-6 && Math.Abs(edge.X2 - FeetToMillimetres) < 1e-6);
        Assert.False(edge.IsCut);
        Assert.Equal(visibleBottom * FeetToMillimetres, Math.Min(edge.Y1, edge.Y2), 6);
        Assert.Equal(3 * FeetToMillimetres, Math.Max(edge.Y1, edge.Y2), 6);
    }

    [Theory]
    [InlineData(2, 600, 100, true)]
    [InlineData(1, 600, 100, false)]
    [InlineData(2, 603, 100, false)]
    [InlineData(2, 600, 20, false)]
    public void Collect_KeepsTheJambBetweenTouchingWindowsOfTheSameHost(
        double adjacentX, int adjacentHost, int scale, bool visible)
    {
        var left = QuadWall(601, [[0, 1, 0], [2, 1, 0], [2, 1, 3], [0, 1, 3]],
            [0, 1, 0], (int)BuiltInCategory.OST_Windows);
        double slope = (4 - adjacentX) / 7.5;
        double normalY = slope / Math.Sqrt(1 + slope * slope);
        var adjacent = QuadWall(602, [[adjacentX, -3, -0.05], [4, 4.5, -0.05], [4, 4.5, 3.05], [adjacentX, -3, 3.05]],
            [-1 / Math.Sqrt(1 + slope * slope), normalY, 0], (int)BuiltInCategory.OST_Windows);
        left.SerializedHostId = 600;
        adjacent.SerializedHostId = adjacentHost;

        var view = ElevationView(900, "South", scale);
        var content = ElevationPrinter.Collect(Document(left, adjacent, view), "south", planeView: view)!;
        double jamb = 2 * FeetToMillimetres;

        Assert.Equal(visible, content.Edges.Any(e => e.CategoryId == left.CategoryId
            && Math.Abs(e.X1 - jamb) < 0.1 && Math.Abs(e.X2 - jamb) < 0.1));
    }

    [Theory]
    [InlineData(600, false, 100, 1)]
    [InlineData(603, false, 100, 0)]
    [InlineData(600, true, 100, 0)]
    [InlineData(600, false, 20, 0)]
    public void Collect_PreservesTheCoplanarJambOfAdjacentHostedWindows(
        int rightHost, bool sameWindow, int scale, int expected)
    {
        int category = (int)BuiltInCategory.OST_Windows;
        var left = QuadWall(601, [[0, 1, 0], [2, 1, 0], [2, 1, 3], [0, 1, 3]], [0, 1, 0], category);
        var right = QuadWall(602, [[2, 1, 0], [4, 1, 0], [4, 1, 3], [2, 1, 3]], [0, 1, 0], category);
        left.SerializedHostId = 600;
        right.SerializedHostId = rightHost;
        var view = ElevationView(900, "South", scale);
        if (sameWindow) left.Geometry!.Faces.AddRange(right.Geometry!.Faces);
        var document = sameWindow ? Document(left, view) : Document(left, right, view);

        var content = Assert.IsType<ElevationPrinter.ElevationContent>(
            ElevationPrinter.Collect(document, "south", planeView: view));

        double jamb = 2 * FeetToMillimetres;
        Assert.Equal(expected, content.Edges.Count(edge => edge.CategoryId == category
            && Math.Abs(edge.X1 - jamb) < 0.1 && Math.Abs(edge.X2 - jamb) < 0.1));
    }

    [Theory]
    [InlineData(true, 0.25)]
    [InlineData(false, 0)]
    public void Collect_ClipsSharedWindowJambAtTheSill(bool sillInFront, double visibleBottom)
    {
        int category = (int)BuiltInCategory.OST_Windows;
        const int host = 600;
        var left = Window(601, 0, 2);
        var right = Window(602, 2, 4);
        var view = ElevationView(900, "South", 100);

        var content = Assert.IsType<ElevationPrinter.ElevationContent>(
            ElevationPrinter.Collect(Document(left, right, view), "south", planeView: view));

        double jambX = 2 * FeetToMillimetres;
        var jamb = Assert.Single(content.Edges, edge => edge.CategoryId == category
            && Math.Abs(edge.X1 - jambX) < 1e-6 && Math.Abs(edge.X2 - jambX) < 1e-6);
        Assert.Equal(visibleBottom * FeetToMillimetres, Math.Min(jamb.Y1, jamb.Y2), 6);
        Assert.Equal(3 * FeetToMillimetres, Math.Max(jamb.Y1, jamb.Y2), 6);

        Element Window(int id, double a, double b)
        {
            var window = QuadWall(id, [[a, 1, 0], [b, 1, 0], [b, 1, 3], [a, 1, 3]], [0, 1, 0], category);
            window.SerializedHostId = host;
            var frame = window.Geometry!.Faces[0];
            frame.PlaneSurface = true;
            frame.InnerVertices = [[[a + 0.2, 1, 0.4], [a + 0.2, 1, 2.6],
                [b - 0.2, 1, 2.6], [b - 0.2, 1, 0.4]]];
            double front = sillInFront ? 0.25 : 1.25;
            double back = front + 0.5;
            window.Geometry.Faces.Add(new GeoFace
            {
                Normal = [0, -1, 2], PlaneSurface = true,
                OuterVertices = [[a, front, 0], [b, front, 0], [b, back, 0.25], [a, back, 0.25]],
            });
            window.Geometry.Faces.Add(new GeoFace
            {
                Normal = [0, -1, 0], PlaneSurface = true,
                OuterVertices = [[a, front, -0.2], [b, front, -0.2], [b, front, 0], [a, front, 0]],
            });
            return window;
        }
    }

    [Theory]
    [InlineData("south", 1, false, 1, 3)]
    [InlineData("south", 0.25, false, 0.5, 3.5)]
    [InlineData("south", 1, true, 0.5, 3.5)]
    [InlineData("section", 1, false, 1, 3)]
    [InlineData("section", 0.25, false, 0.5, 3.5)]
    [InlineData("section", 1, true, 0.5, 3.5)]
    public void Collect_ClipsARecessedSashAtItsOwnOpaqueFrameOpening(
        string direction, double sashDepth, bool transparentFrame, double bottom, double top)
    {
        int category = (int)BuiltInCategory.OST_Windows;
        var window = QuadWall(601, [[0, 0.5, 0], [4, 0.5, 0], [4, 0.5, 4], [0, 0.5, 4]], [0, 1, 0], category);
        window.SerializedHostId = 600;
        var frame = window.Geometry!.Faces[0];
        frame.PlaneSurface = true;
        frame.InnerVertices = [[[1, 0.5, 1], [1, 0.5, 3], [3, 0.5, 3], [3, 0.5, 1]]];
        var material = new Element { Id = 602, SerializedMaterialTransparency = transparentFrame ? 0.5 : 0 };
        frame.RenderStyleId = material.Id;
        window.Geometry.Faces.Add(new GeoFace
        {
            Normal = [0, 1, 0], PlaneSurface = true,
            OuterVertices = [[0.5, sashDepth, 0.5], [2, sashDepth, 0.5],
                [2, sashDepth, 3.5], [0.5, sashDepth, 3.5]],
        });
        var view = ElevationView(900, "South", 100);
        var document = Document(window, view, material);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };

        var content = Assert.IsType<ElevationPrinter.ElevationContent>(
            ElevationPrinter.Collect(document, direction, planeView: view));

        double sashJambX = 2 * FeetToMillimetres;
        var jamb = Assert.Single(content.Edges, e => Math.Abs(e.X1 - sashJambX) < 1e-6
            && Math.Abs(e.X2 - sashJambX) < 1e-6);
        Assert.Equal(bottom * FeetToMillimetres, Math.Min(jamb.Y1, jamb.Y2), 6);
        Assert.Equal(top * FeetToMillimetres, Math.Max(jamb.Y1, jamb.Y2), 6);
    }

    [Theory]
    [InlineData("section", BuiltInCategory.OST_Walls, true, 9, true, 100)]
    [InlineData("section", BuiltInCategory.OST_Walls, true, 6, false, 100)]
    [InlineData("section", BuiltInCategory.OST_Walls, false, 9, false, 100)]
    [InlineData("east", BuiltInCategory.OST_StairsRailing, true, 9, true, 100)]
    [InlineData("east", BuiltInCategory.OST_StairsRailing, true, 6, false, 100)]
    [InlineData("east", BuiltInCategory.OST_StairsRailing, false, 9, false, 100)]
    [InlineData("east", BuiltInCategory.OST_Stairs, true, 9, true, 100)]
    [InlineData("east", BuiltInCategory.OST_LightingFixtures, true, 9, true, 100)]
    [InlineData("east", BuiltInCategory.OST_LightingFixtures, true, 6, false, 100)]
    [InlineData("east", BuiltInCategory.OST_LightingFixtures, false, 9, false, 100)]
    [InlineData("east", BuiltInCategory.OST_Furniture, true, 9, true, 100)]
    [InlineData("east", BuiltInCategory.OST_Floors, true, 9, true, 100)]
    [InlineData("east", BuiltInCategory.OST_Floors, true, 6, false, 100)]
    [InlineData("east", BuiltInCategory.OST_Floors, false, 9, false, 100)]
    [InlineData("section", BuiltInCategory.OST_ElectricalEquipment, true, 9, true, 20)]
    [InlineData("section", BuiltInCategory.OST_ElectricalEquipment, true, 6, false, 20)]
    [InlineData("section", BuiltInCategory.OST_ElectricalEquipment, false, 9, false, 20)]
    public void Collect_ClipsOnlyTheEdgeSpanBehindACurtainPane(
        string direction, BuiltInCategory category, bool opaque, double paneDepth, bool clipped, int scale)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, scale);
        if (scale == 20)
            view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -1, -1, 7, 5, true);
        var model = QuadWall(600, [[7, 0, 0], [7, 6, 0], [7, 6, 3], [7, 0, 3]], [1, 0, 0], (int)category);
        model.Geometry!.Faces[0].PlaneSurface = true;
        var glass = new Element { Id = 601, SerializedMaterialTransparency = 0.8 };
        var panel = QuadWall(602, [[paneDepth, 1, 1], [paneDepth, 2, 1], [paneDepth, 2, 4], [paneDepth, 1, 4]],
            [1, 0, 0], (int)BuiltInCategory.OST_CurtainWallPanels);
        panel.Geometry!.Faces[0].PlaneSurface = true;
        panel.Geometry.Faces[0].RenderStyleId = glass.Id;
        var document = Document(view, model, panel, glass);
        if (opaque)
        {
            document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
            if (direction != "section") document.RawData.OpaqueViewsWithSurfacePatterns = new HashSet<int> { view.Id };
        }

        var content = ElevationPrinter.Collect(document, direction, planeView: view)!;

        var spans = content.Edges.Where(edge => edge.CategoryId == model.CategoryId && !edge.IsCut
                && Math.Abs(edge.Y1 - 3 * FeetToMillimetres) < 1e-6 && Math.Abs(edge.Y2 - edge.Y1) < 1e-6)
            .Select(edge => (Math.Min(edge.X1, edge.X2) / FeetToMillimetres, Math.Max(edge.X1, edge.X2) / FeetToMillimetres))
            .OrderBy(span => span.Item1).ToArray();
        (double Start, double End)[] expected = clipped ? [(0, 1), (2, 6)] : [(0, 6)];
        Assert.Equal(expected.Length, spans.Length);
        for (int i = 0; i < spans.Length; i++)
        {
            Assert.Equal(expected[i].Start, spans[i].Item1, 6);
            Assert.Equal(expected[i].End, spans[i].Item2, 6);
        }
    }

    [Theory]
    [InlineData(9, true)]
    [InlineData(6, false)]
    public void Collect_ClipsOnlyTheEdgeSpanBehindATranslucentFixture(double fixtureDepth, bool clipped)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -1, -1, 7, 5, true);
        var furniture = QuadWall(600, [[7, 0, 0], [7, 6, 0], [7, 6, 3], [7, 0, 3]], [1, 0, 0],
            (int)BuiltInCategory.OST_Furniture);
        furniture.Geometry!.Faces[0].PlaneSurface = true;
        var glass = new Element { Id = 601, SerializedMaterialTransparency = 0.975 };
        var fixture = QuadWall(602, [[fixtureDepth, 2, 1], [fixtureDepth, 4, 1],
                [fixtureDepth, 4, 4], [fixtureDepth, 2, 4]], [1, 0, 0], (int)BuiltInCategory.OST_PlumbingFixtures);
        fixture.Geometry!.Faces[0].PlaneSurface = true;
        fixture.Geometry.Faces[0].RenderStyleId = glass.Id;
        var document = Document(view, furniture, fixture, glass);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        var spans = content.Edges.Where(edge => edge.CategoryId == furniture.CategoryId
                && Math.Abs(edge.Y1 - 3 * FeetToMillimetres) < 1e-6 && Math.Abs(edge.Y2 - edge.Y1) < 1e-6)
            .Select(edge => (Math.Round(Math.Min(edge.X1, edge.X2) / FeetToMillimetres, 6),
                Math.Round(Math.Max(edge.X1, edge.X2) / FeetToMillimetres, 6))).OrderBy(span => span.Item1).ToArray();
        (double Start, double End)[] expected = clipped ? [(0, 2), (4, 6)] : [(0, 6)];
        Assert.Equal(expected, spans);
    }

    [Theory]
    [InlineData(9, 1)]
    [InlineData(6, 3)]
    [InlineData(3, 0)]
    public void Collect_ClipsAnObliqueWallEdgeAgainstAFacadeCurtainPane(double paneX, double clipStart)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        var wall = QuadWall(600, [[8, 0, 0], [4, 6, 0], [4, 6, 3], [8, 0, 3]],
            [3 / Math.Sqrt(13), 2 / Math.Sqrt(13), 0]);
        wall.Geometry!.Faces[0].PlaneSurface = true;
        var glass = new Element { Id = 601, SerializedMaterialTransparency = 0.8 };
        var panel = QuadWall(602, [[paneX, 1, 1], [paneX, 5, 1], [paneX, 5, 4], [paneX, 1, 4]],
            [1, 0, 0], (int)BuiltInCategory.OST_CurtainWallPanels);
        panel.Geometry!.Faces[0].PlaneSurface = true;
        panel.Geometry.Faces[0].RenderStyleId = glass.Id;
        var document = Document(view, wall, panel, glass);
        document.RawData.OpaqueViewsWithSurfacePatterns = new HashSet<int> { view.Id };

        var content = ElevationPrinter.Collect(document, "east", planeView: view)!;
        var spans = content.Edges.Where(edge => edge.CategoryId == wall.CategoryId
                && Math.Abs(edge.Y1 - 3 * FeetToMillimetres) < 1e-6 && Math.Abs(edge.Y2 - edge.Y1) < 1e-6)
            .Select(edge => (Start: Math.Min(edge.X1, edge.X2) / FeetToMillimetres,
                End: Math.Max(edge.X1, edge.X2) / FeetToMillimetres))
            .OrderBy(span => span.Start).ToArray();
        if (clipStart == 0)
        {
            Assert.Equal((0d, 6d), Assert.Single(spans));
            return;
        }
        Assert.Equal(2, spans.Length);
        Assert.Equal(0, spans[0].Start, 6);
        Assert.InRange(spans[0].End, clipStart - 0.001, clipStart + 0.001);
        Assert.Equal(5, spans[1].Start, 6);
        Assert.Equal(6, spans[1].End, 6);
    }

    [Theory]
    [InlineData(true, 9, 0.75)]
    [InlineData(true, 6, 0.75)]
    [InlineData(false, 9, 0)]
    public void Collect_PreservesWallEndBelowACutSlabAndCurtainPane(bool cutSlab, double paneX, double lowerSpanTop)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        var wall = QuadWall(600, [[7, 1, 0], [7, 5, 0], [7, 5, 3], [7, 1, 3]], [1, 0, 0]);
        wall.Geometry!.Faces[0].PlaneSurface = true;
        var glass = new Element { Id = 601, SerializedMaterialTransparency = 0.8 };
        var panel = QuadWall(602, [[paneX, 0, 1], [paneX, 2, 1], [paneX, 2, 3], [paneX, 0, 3]],
            [1, 0, 0], (int)BuiltInCategory.OST_CurtainWallPanels);
        panel.Geometry!.Faces[0].PlaneSurface = true;
        panel.Geometry.Faces[0].RenderStyleId = glass.Id;
        var floor = new Element
        {
            Id = 603, CategoryId = (int)BuiltInCategory.OST_Floors,
            Geometry = ZoneBox(0.75, 1, 0, 2), BoundingBox = [8, 0, 0.75, 12, 2, 1],
        };
        var document = cutSlab ? Document(view, wall, panel, glass, floor) : Document(view, wall, panel, glass);
        document.RawData.OpaqueViewsWithSurfacePatterns = new HashSet<int> { view.Id };

        var content = ElevationPrinter.Collect(document, "east", planeView: view)!;
        var wallEnd = content.Edges.Where(edge => edge.CategoryId == wall.CategoryId
            && Math.Abs(edge.X1 - FeetToMillimetres) < 1e-6 && Math.Abs(edge.X2 - edge.X1) < 1e-6
            && Math.Min(edge.Y1, edge.Y2) < 0.75 * FeetToMillimetres - 1e-6);
        if (lowerSpanTop == 0) Assert.Empty(wallEnd);
        else
        {
            var edge = Assert.Single(wallEnd);
            Assert.Equal(0, Math.Min(edge.Y1, edge.Y2), 6);
            Assert.Equal(lowerSpanTop, Math.Max(edge.Y1, edge.Y2) / FeetToMillimetres, 6);
        }
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public void Collect_PrintsCurtainPanelsThroughNativeWallOpenings(bool complete, bool opening, bool visible)
    {
        var view = new Element
        {
            Id = 900, ViewOrigin = [0, 0, 0], ViewDirection = [0, 1, 0],
            ViewHorizontalDirection = [1, 0, 0], ViewVerticalDirection = [0, 0, 1],
        };
        var wall = QuadWall(601, [[0, 1, 0], [8, 1, 0], [8, 1, 8], [0, 1, 8]], [0, -1, 0]);
        wall.Geometry!.Faces[0].PlaneSurface = true;
        if (opening) wall.Geometry.Faces[0].InnerVertices = [[[1, 1, 1], [7, 1, 1], [7, 1, 7], [1, 1, 7]]];
        var curtain = QuadWall(602, [[1, 2, 1], [7, 2, 1], [7, 2, 7], [1, 2, 7]], [0, -1, 0]);
        var type = new Element { Id = 603, SerializedOwnElementClassId = 2559 }; // NewCurtainWallType
        curtain.TypeId = type.Id;
        int panel = (int)BuiltInCategory.OST_CurtainWallPanels;
        var glass = QuadWall(604, [[2, 3, 2], [6, 3, 2], [6, 3, 6], [2, 3, 6]], [0, -1, 0], panel);
        glass.SerializedHostId = curtain.Id;
        curtain.SerializedCurtainPanelOrder = complete ? [glass.Id] : [glass.Id, 605];
        glass.Geometry!.Faces[0].PlaneSurface = true;
        glass.Geometry.Faces[0].NestedRenderStyleId = 606;
        glass.Geometry.Faces[0].ModelPattern = new(800, [2, 3, 2], [1, 0, 0], [0, 0, 1]);
        var material = new Element { Id = 606, SerializedMaterialTransparency = 0.9 };
        var document = Document(view, wall, curtain, type, glass, material);
        document.RawData.OpaqueViewsWithSurfacePatterns = new HashSet<int> { view.Id };
        document.RawData.GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
        {
            [607] = ((int)BuiltInCategory.OST_FillPatterns, -1, 1, 2, 0, 0),
        };
        document.RawData.PenWidthTable = (new Dictionary<int, double[]> { [100] = [0.3 / 864, 0.6 / 864] }, []);
        document.RawData.MaterialPatterns = new Dictionary<int, (int, int, int?)> { [material.Id] = (-1, 800, 0) };
        document.RawData.FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
        {
            [800] = ("Glass", [new(Math.PI / 3, 0, 0, 0.5, 2, [1, 2], Target: 1, Orientation: 0)]),
        };

        var content = ElevationPrinter.Collect(document, "south", planeView: view)!;
        Assert.Equal(opening, content.FaceOpenings != null);
        Assert.Equal(complete ? 2 : 3, content.Faces.Count);
        Assert.Equal(visible, content.Edges.Any(edge => edge.CategoryId == panel));
        var hatch = Assert.Single(content.ModelHatches!).Value;
        Assert.Equal(0.6 * 25.4 / 72, hatch.Width, 6);
        var grid = Assert.Single(hatch.Grids);
        Assert.Equal(2 * FeetToMillimetres, grid.Spacing, 6);
        Assert.Equal(0.5 * FeetToMillimetres, grid.Shift, 6);
    }

    [Theory]
    [InlineData(0, false, false)]
    [InlineData(0.25, false, true)]
    [InlineData(0, true, true)]
    public void Collect_ReplacesAnIncompleteCurtainHostCutWhenVisiblePartsCoverItsHeight(
        double gap, bool hideTopMullion, bool fallback)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        var type = new Element { Id = 601, SerializedOwnElementClassId = 2559 }; // NewCurtainWallType
        var host = new Element
        {
            Id = 600, TypeId = type.Id, CategoryId = (int)BuiltInCategory.OST_Walls,
            Location = new LocationCurve { CurveType = "Line", Direction = [1, 0, 0] },
            Geometry = ZoneBox(0, 4, 0, 0.1), SerializedCurtainPanelOrder = [602, 605],
        };
        var panel = Part(602, BuiltInCategory.OST_CurtainWallPanels, 1, 3 - gap, -0.2, -0.1);
        var lower = Part(603, BuiltInCategory.OST_CurtainWallMullions, 0, 1, -0.25, 0.15);
        var upper = Part(604, BuiltInCategory.OST_CurtainWallMullions, 3, 4, -0.25, 0.15);
        var unresolved = new Element { Id = 605, CategoryId = panel.CategoryId, SerializedHostId = host.Id };
        var document = Document(view, type, host, panel, lower, upper, unresolved);
        if (hideTopMullion)
            document.RawData.ViewHiddenElements = new Dictionary<int, HashSet<int>> { [view.Id] = [upper.Id] };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        Assert.Equal(fallback, content.Edges.Any(e => e.IsCut && e.CategoryId == host.CategoryId));
        Assert.Contains(content.Edges, edge => edge.IsCut && edge.CategoryId == panel.CategoryId);

        Element Part(int id, BuiltInCategory category, double bottom, double top, double left, double right)
        {
            var geometry = ZoneBox(bottom, top, left, right);
            geometry.BrepSolids = [new() { IsClosed = true, FaceIndices = [.. Enumerable.Range(0, geometry.Faces.Count)] }];
            return new Element
            {
                Id = id, CategoryId = (int)category, SerializedHostId = host.Id, SerializedCurtainHostId = host.Id,
                Geometry = geometry,
            };
        }
    }

    [Theory]
    [InlineData(20, true, true)]
    [InlineData(20, false, false)]
    [InlineData(100, true, false)]
    public void Collect_OpensTheCurtainFallbackOnlyForKnownGlazedPanels(int scale, bool transparent, bool opens)
    {
        var view = SectionView(900, [0, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, scale);
        var curtain = QuadWall(600, [[-1, 0, 0], [-1, 8, 0], [-1, 8, 4], [-1, 0, 4]], [1, 0, 0]);
        curtain.Geometry!.Faces[0].PlaneSurface = true;
        var type = new Element { Id = 601, SerializedOwnElementClassId = 2559 }; // NewCurtainWallType
        curtain.TypeId = type.Id;
        int category = (int)BuiltInCategory.OST_CurtainWallPanels;
        var panel = QuadWall(602, [[-2, 1, 1], [-2, 3, 1], [-2, 3, 3], [-2, 1, 3]], [1, 0, 0], category);
        var unresolved = new Element { Id = 603, CategoryId = category, SerializedHostId = curtain.Id };
        var material = new Element { Id = 604, SerializedMaterialTransparency = transparent ? 0.9 : 0 };
        panel.SerializedHostId = curtain.Id;
        panel.Geometry!.Faces[0].PlaneSurface = true;
        panel.Geometry.Faces[0].RenderStyleId = material.Id;
        panel.Geometry.Faces[0].ModelPattern = new(800, [-2, 1, 1], [0, 1, 0], [0, 0, 1]);
        curtain.SerializedCurtainPanelOrder = [panel.Id, unresolved.Id, panel.Id];

        var document = Document(view, curtain, type, panel, unresolved, material);
        document.RawData.OpaqueViewsWithSurfacePatterns = new HashSet<int> { view.Id };
        document.RawData.MaterialPatterns = new Dictionary<int, (int, int, int?)> { [material.Id] = (-1, 800, 0) };
        document.RawData.FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
        {
            [800] = ("Glass", [new(Math.PI / 3, 0, 0, 0, 2, [1, 2], Target: 1, Orientation: 0)]),
        };

        var result = ElevationPrinter.Collect(document, "section", planeView: view)!;

        Assert.Equal(2, result.Faces.Count);
        Assert.Equal(opens, result.FaceOpenings != null);
        if (opens)
        {
            var opening = Assert.Single(Assert.Single(result.FaceOpenings!).Value);
            Assert.Equal(4, opening.Count);
            Assert.Equal(FeetToMillimetres, opening.Min(point => point.X), 6);
            Assert.Equal(3 * FeetToMillimetres, opening.Max(point => point.X), 6);
            Assert.Single(result.ModelHatches!);
            Assert.Contains(result.Edges, edge => edge.CategoryId == category);
        }
    }

    [Theory]
    [InlineData("south", false)]
    [InlineData("south", true)]
    [InlineData("section", false)]
    [InlineData("section", true)]
    public void Collect_ProjectsTheWallGridAroundItsOpening(string direction, bool showPatterns)
    {
        var view = new Element
        {
            Id = 900, ViewOrigin = [0, -2, 0], ViewDirection = [0, 1, 0],
            ViewHorizontalDirection = [1, 0, 0], ViewVerticalDirection = [0, 0, 1],
        };
        var wall = QuadWall(600, [[0, 0, 0], [4, 0, 0], [4, 0, 3], [0, 0, 3]], [0, -1, 0]);
        var face = Assert.Single(wall.Geometry!.Faces);
        face.PlaneSurface = true;
        face.RenderStyleId = 701;
        face.InnerVertices = [[[1, 0, 1], [2, 0, 1], [2, 0, 2], [1, 0, 2]]];
        var document = Document(view, wall);
        document.RawData.OpaqueViewsWithSurfacePatterns = showPatterns ? new HashSet<int> { view.Id } : [];
        document.RawData.MaterialPatterns = new Dictionary<int, (int, int, int?)> { [701] = (-1, 800, 0) };
        var grid = new TfBlockDeserializer.PatternGrid(Math.PI / 2, 0, 0, 0, 0.01, [], Target: 0, Orientation: 0);
        document.RawData.FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
        {
            [800] = ("Cladding", [grid]),
        };

        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        var content = ElevationPrinter.Collect(document, direction, planeView: view)!;
        if (!showPatterns)
        {
            Assert.Null(content.Hatch);
            return;
        }
        Assert.NotNull(content.Hatch);
        Assert.Same(grid, Assert.Single(content.Hatch.Faces).Value.Grid);
        var page = new PdfDocument().AddPage(PdfPageSize.A1.Landscape);
        ElevationPrinter.DrawContent(page, content, 100, 10, 10);
        string pattern = page.Content.Split("q /Pattern cs /P0 scn\n")[1].Split("f Q\n")[0];
        Assert.Equal(2, CountOccurrences(pattern, "h "));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Collect_UsesTheNeutralSurfaceToneOnPatternedFinishesInALitCallout(bool callout)
    {
        var view = SectionView(900, [0, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        view.ViewCrop = new ViewCropFrame(0, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -2, -2, 6, 6, true);
        if (callout) view.SectionViewerId = 905;
        var wall = QuadWall(601, [[-2, 0, 0], [-2, 4, 0], [-2, 4, 3], [-2, 0, 3]], [1, 0, 0]);
        var face = Assert.Single(wall.Geometry!.Faces);
        face.PlaneSurface = true;
        face.RenderStyleId = 701;
        wall.TypeId = 702;
        var wallType = new Element
        {
            Id = 702, SerializedBasicWallTypeFunction = 1,
            SerializedHostTypeLayers =
            [
                new(BitConverter.DoubleToInt64Bits(0.05), 5, 0, 701, -1, 0, 0),
                new(BitConverter.DoubleToInt64Bits(0.3), 1, 0, 703, -1, 0, 0),
            ],
        };
        var document = Document(view, wall, wallType);
        document.RawData.SectionViews = new Dictionary<int, (int, double, IReadOnlyList<double[]>?)> { [905] = (904, 50, null) };
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        document.RawData.OpaqueViewsWithSurfacePatterns = new HashSet<int> { view.Id };
        document.RawData.ViewAmbientFractions = new Dictionary<int, double> { [view.Id] = 0.8 };
        document.RawData.ViewAmbientLight = new Dictionary<int, double> { [view.Id] = 0.8 };
        document.RawData.MaterialPatterns = new Dictionary<int, (int, int, int?)> { [701] = (-1, 800, 0) };
        var grid = new TfBlockDeserializer.PatternGrid(Math.PI / 2, 0, 0, 0, 0.01, [], Target: 0, Orientation: 0);
        document.RawData.FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
        {
            [800] = ("Cladding", [grid]),
        };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;
        var finish = Assert.Single(content.Hatch!.Faces).Key;
        Assert.Equal(callout ? 253 / 255d : (double?)null, content.FaceFills?.GetValueOrDefault(finish));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Collect_ProjectsTheRoofGridOnTheExteriorLayer(bool showPatterns)
    {
        double diagonal = Math.Sqrt(0.5);
        double[][] exterior = [[0, -2, 0], [4, -2, 0], [4, 2, 4], [0, 2, 4]];
        double[][] interior = [[0, -3, -2], [4, -3, -2], [4, 0, 1], [0, 0, 1]];
        var roof = QuadWall(600, exterior, [0, -diagonal, diagonal], (int)BuiltInCategory.OST_Roofs);
        var roofFaces = roof.Geometry!.Faces;
        roofFaces[0].ModelPattern = new(800, exterior[0], [1, 0, 0], [0, diagonal, diagonal]);
        roofFaces[0].InnerVertices = [[[1, -1.5, 0.5], [2, -1.5, 0.5], [2, -1.25, 0.75], [1, -1.25, 0.75]]];
        roofFaces.Add(Face([interior[3], interior[2], interior[1], interior[0]], [0, diagonal, -diagonal]));
        roofFaces.Add(Face([exterior[0], interior[0], interior[1], exterior[1]], [0, -2, 1]));
        roofFaces.Add(Face([exterior[1], interior[1], interior[2], exterior[2]], [1, 0, 0]));
        roofFaces.Add(Face([exterior[2], interior[2], interior[3], exterior[3]], [0, -3, 2]));
        roofFaces.Add(Face([exterior[3], interior[3], interior[0], exterior[0]], [-1, 0, 0]));
        foreach (var face in roofFaces)
        {
            face.PlaneSurface = true;
            face.GeometryNode = 1;
        }
        roof.Geometry.BrepSolids = [new() { IsClosed = true, FaceIndices = [0, 1, 2, 3, 4, 5] }];
        var view = new Element
        {
            Id = 900, ViewOrigin = [0, -12, 0], ViewDirection = [0, 1, 0],
            ViewHorizontalDirection = [1, 0, 0], ViewVerticalDirection = [0, 0, 1],
        };
        var document = Document(view, roof);
        document.RawData.OpaqueViewsWithSurfacePatterns = showPatterns ? new HashSet<int> { view.Id } : new HashSet<int>();
        document.RawData.FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
        {
            [800] = ("Seams", [new(Math.PI / 2, 0, 0, 0, 2, [], Target: 1)]),
        };

        var content = ElevationPrinter.Collect(document, "south", planeView: view)!;
        if (!showPatterns)
        {
            Assert.Null(content.ModelHatches);
            return;
        }
        var (polygon, hatch) = Assert.Single(content.ModelHatches!);
        var grid = Assert.Single(hatch.Grids);
        Assert.Equal(2 * FeetToMillimetres, grid.Spacing, 6);
        Assert.Equal(Math.PI / 2, grid.Angle, 6);
        Assert.Single(hatch.Holes);
        int exteriorIndex = content.Faces.FindIndex(face => ReferenceEquals(face.Points, polygon));
        int interiorIndex = content.Faces.FindIndex(face => face.Points.Min(p => p.Y) < 0
            && Math.Abs(face.Points.Max(p => p.Y) - FeetToMillimetres) < 1e-6);
        Assert.True(interiorIndex >= 0 && interiorIndex < exteriorIndex);

        var page = new PdfDocument().AddPage(PdfPageSize.A1.Landscape);
        ElevationPrinter.DrawContent(page, content, 100, 10, 10);
        string pattern = page.Content.Split("q /Pattern cs /P0 scn\n")[1].Split("f Q\n")[0];
        Assert.Equal(2, CountOccurrences(pattern, "h "));

        static GeoFace Face(double[][] vertices, double[] normal) => new() { OuterVertices = [.. vertices], Normal = normal };
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    public void Collect_ShowsSkylightOnlyThroughItsRoofOpening(bool opening, bool oppositeSlope, bool visible)
    {
        var roof = WallWithFace(600);
        roof.CategoryId = (int)BuiltInCategory.OST_Roofs;
        var faces = roof.Geometry!.Faces!;
        if (opening)
            faces[0].InnerVertices = [[[0.5, 0, 0.5], [2.5, 0, 0.5], [2.5, 0, 2.5], [0.5, 0, 2.5]]];
        if (oppositeSlope)
            faces.Add(QuadWall(602, [[0, -0.25, 0], [4, -0.25, 0], [4, -0.85, 3], [0, -0.85, 3]],
                [0, 1, 0.2]).Geometry!.Faces![0]);
        var skylight = QuadWall(601, [[1, 1, 1], [2, 1, 1], [2, 1, 2], [1, 1, 2]],
            [0, 1, 0], (int)BuiltInCategory.OST_Windows);
        skylight.SerializedHostId = roof.Id;

        var content = ElevationPrinter.Collect(Document(roof, skylight), "south")!;

        Assert.Equal(visible ? 4 : 0, content.Edges.Count(edge => edge.CategoryId == skylight.CategoryId));
    }

    [Theory]
    [InlineData(0.25, false)]
    [InlineData(2.0, true)]
    public void Collect_ComparesSkylightDepthAtTheRoofFace(double x, bool visible)
    {
        var roof = QuadWall(600, [[0, 0, 0], [4, 4, 0], [4, 4, 3], [0, 0, 3]],
            [-1, 1, 0], (int)BuiltInCategory.OST_Roofs);
        var skylight = QuadWall(601, [[x, 1, 1], [x + 0.5, 1, 1], [x + 0.5, 1, 2], [x, 1, 2]],
            [0, 1, 0], (int)BuiltInCategory.OST_Windows);
        skylight.SerializedHostId = roof.Id;

        var content = ElevationPrinter.Collect(Document(roof, skylight), "south")!;

        Assert.Equal(visible ? 4 : 0, content.Edges.Count(edge => edge.CategoryId == skylight.CategoryId));
    }

    [Theory]
    [InlineData(true, (int)BuiltInCategory.OST_Walls)]
    [InlineData(false, (int)BuiltInCategory.OST_Materials)]
    public void Collect_OnlyPlacedGeometryWithMaterialCategoryCanHideAWall(bool discovered, int visibleCategory)
    {
        var view = SectionView(900, [0, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 50);
        var wall = QuadWall(600, [[-2, 0, 0], [-2, 4, 0], [-2, 4, 3], [-2, 0, 3]], [1, 0, 0]);
        var material = QuadWall(601, [[-1, -1, -1], [-1, 5, -1], [-1, 5, 4], [-1, -1, 4]],
            [1, 0, 0], (int)BuiltInCategory.OST_Materials);
        material.IsDiscovered = discovered;

        var content = ElevationPrinter.Collect(Document(view, wall, material), "section", planeView: view)!;
        Assert.Equal(discovered ? 1 : 2, content.Faces.Count);
        Assert.Equal(4, content.Edges.Count);
        Assert.All(content.Edges, edge => Assert.Equal(visibleCategory, edge.CategoryId));
    }

    [Theory]
    [InlineData(2.0, true)]
    [InlineData(3.0, false)]
    public void Collect_SectionCropDoesNotInkArtificialFaceBorders(double wallEnd, bool rightEdgeIsNative)
    {
        var view = SectionView(900, [0, 0, 0]);
        var wall = QuadWall(600, [[-2, 0, 0], [-2, wallEnd, 0], [-2, wallEnd, 3], [-2, 0, 3]], [1, 0, 0]);
        double left = 0.5 * FeetToMillimetres;
        double right = 2 * FeetToMillimetres;

        var content = ElevationPrinter.Collect(Document(view, wall), "section", planeView: view,
            cropWindow: (left, -FeetToMillimetres, right, 4 * FeetToMillimetres))!;

        Assert.Single(content.Faces);
        Assert.Equal(rightEdgeIsNative ? 3 : 2, content.Edges.Count);
        Assert.DoesNotContain(content.Edges, edge => Math.Abs(edge.X1 - left) < 1e-6 && Math.Abs(edge.X2 - left) < 1e-6);
        Assert.Equal(rightEdgeIsNative, content.Edges.Any(edge =>
            Math.Abs(edge.X1 - right) < 1e-6 && Math.Abs(edge.X2 - right) < 1e-6));
        Assert.Equal(2, content.Edges.Count(edge => Math.Abs(edge.Y1 - edge.Y2) < 1e-6));
    }

    [Theory]
    [InlineData(false, false, "section", true)]
    [InlineData(true, false, "section", true)]
    [InlineData(false, true, "section", true)]
    [InlineData(true, true, "section", true)]
    // The saved category list holds whatever the view's display mode: a see-through section, detail or elevation too.
    [InlineData(true, false, "section", false)]
    [InlineData(true, true, "section", false)]
    [InlineData(true, false, "south", false)]
    public void Collect_SkipsTheViewsHiddenGeometry(bool byCategory, bool detail, string direction, bool opaque)
    {
        var view = SectionView(900, [0, 0, 0]);
        var other = SectionView(901, [0, 0, 0]);
        var wall = QuadWall(600, [[-2, 0, 0], [-2, 4, 0], [-2, 4, 3], [-2, 0, 3]], [1, 0, 0]);
        var cover = QuadWall(601, [[-1, -1, -1], [-1, 5, -1], [-1, 5, 4], [-1, -1, 4]],
            [1, 0, 0], (int)BuiltInCategory.OST_Mass);
        var document = Document(view, other, wall, cover);
        foreach (var section in new[] { view, other })
        {
            Add(section, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 50);
            section.ViewCrop = new ViewCropFrame(0, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -5, -5, 5, 5, true);
        }
        if (opaque) document.RawData.OpaquePlanViews = new HashSet<int> { view.Id, other.Id };
        if (byCategory)
            document.RawData.ViewHiddenCategories = new Dictionary<int, HashSet<int>> { [view.Id] = [(int)BuiltInCategory.OST_Mass] };
        else
            document.RawData.ViewHiddenElements = new Dictionary<int, HashSet<int>> { [view.Id] = [cover.Id] };

        ElevationPrinter.ElevationContent Collect(Element section) =>
            ElevationPrinter.Collect(document, direction, planeView: section, isDetail: detail,
                cropWindow: detail ? SheetComposer.CropContentRect(section.ViewCrop!) : null)!;

        var content = Collect(view);
        Assert.Single(content.Faces);
        Assert.Contains(content.Edges, edge => edge.CategoryId == wall.CategoryId);
        var both = Collect(other);
        Assert.Equal(2, both.Faces.Count);
        Assert.DoesNotContain(both.Edges, edge => edge.CategoryId == wall.CategoryId);
    }

    [Theory]
    // The view's own phase and filter: "Show Complete" leaves out what its phase demolishes, "Show All" keeps it.
    [InlineData("section", false, 1)]
    [InlineData("section", true, 2)]
    // A view shows only the primary option of a set, and so does the 3D stand-in collected without a view.
    [InlineData("iso", true, 2)]
    public void Collect_LeavesOutWhatThePhaseFilterAndTheDesignOptionsDoNotShow(string direction, bool showAll, int faces)
    {
        var view = SectionView(900, [0, 0, 0]);
        Add(view, BuiltInParameter.VIEW_PHASE, StorageType.ElementId, 20);
        Add(view, BuiltInParameter.VIEW_PHASE_FILTER, StorageType.ElementId, 800);
        view.NativeStoredParameterIds = [(int)BuiltInParameter.VIEW_PHASE, (int)BuiltInParameter.VIEW_PHASE_FILTER];
        var filter = new Element { Id = 800, SerializedPhaseStatusPresentation = showAll ? [0, 0, 2, 2, 1, 2, 0] : [0, 0, 1, 0, 1, 0, 0] };
        var wall = QuadWall(600, [[-2, 0, 0], [-2, 4, 0], [-2, 4, 3], [-2, 0, 3]], [1, 0, 0]);
        wall.SerializedCreatedPhaseId = 20;
        var demolished = QuadWall(601, [[-2, 6, 0], [-2, 9, 0], [-2, 9, 3], [-2, 6, 3]], [1, 0, 0]);
        demolished.SerializedCreatedPhaseId = 10;
        // The view demolishes it. The view-less case leaves it standing: only the design option rule is tested there.
        demolished.SerializedDemolishedPhaseId = direction == "iso" ? -1 : 20;
        var option = QuadWall(602, [[-2, 12, 0], [-2, 15, 0], [-2, 15, 3], [-2, 12, 3]], [1, 0, 0]);
        option.NativeHeaderDesignOptionId = 52;
        var document = Document(view, filter, wall, demolished, option,
            new Element { Id = 50, NativePrimaryDesignOptionId = 51 }, new Element { Id = 51, NativeDesignOptionSetId = 50 },
            new Element { Id = 52, NativeDesignOptionSetId = 50 });
        document.RawData.SerializedProjectPhaseIds = [10, 20, 30];

        var content = ElevationPrinter.Collect(document, direction, planeView: direction == "iso" ? null : view)!;

        Assert.Equal(faces, content.Faces.Count);
    }

    [Theory]
    [InlineData((int)BuiltInCategory.OST_Mass, "section", true, 1)]
    [InlineData((int)BuiltInCategory.OST_MassForm, "section", true, 1)]
    [InlineData((int)BuiltInCategory.OST_MassForm, "south", true, 1)]
    // The isometric stand-in for a 3D view is collected without a view.
    [InlineData((int)BuiltInCategory.OST_MassForm, "iso", true, 1)]
    // Without an exact element table the owner proves nothing, and other categories keep their family content.
    [InlineData((int)BuiltInCategory.OST_MassForm, "section", false, 2)]
    [InlineData((int)BuiltInCategory.OST_GenericModel, "section", true, 2)]
    public void Collect_LeavesOutAMassFamilysOwnForms(int category, string direction, bool exactTable, int faces)
    {
        var view = SectionView(900, [0, 0, 0]);
        var wall = QuadWall(600, [[-2, 0, 0], [-2, 4, 0], [-2, 4, 3], [-2, 0, 3]], [1, 0, 0]);
        var form = QuadWall(601, [[-1, -1, -1], [-1, 5, -1], [-1, 5, 4], [-1, -1, 4]], [1, 0, 0], category);
        var family = new Element { Id = 602, NativeRootClassName = "Family", NativeRootClassChain = ["Family"] };
        form.SerializedOwningElementId = family.Id;
        var document = Document(view, wall, form, family);
        document.RawData.ElemTableIsExact = exactTable;

        var content = ElevationPrinter.Collect(document, direction, planeView: direction == "iso" ? null : view)!;

        Assert.Equal(faces, content.Faces.Count);
        Assert.Equal(faces == 1, content.Edges.Any(edge => edge.CategoryId == wall.CategoryId));
    }

    // Revit 2022 reports the Parts category hidden, and shows no part, in the see-through South and West elevations of
    // rst_basic.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Collect_HidesListedPartsInASeeThroughViewToo(bool detail)
    {
        var view = SectionView(900, [0, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 50);
        view.ViewCrop = new ViewCropFrame(0, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -5, -5, 5, 5, true);
        var wall = QuadWall(600, [[-2, 0, 0], [-2, 4, 0], [-2, 4, 3], [-2, 0, 3]], [1, 0, 0]);
        var part = QuadWall(601, [[-1, -1, -1], [-1, 5, -1], [-1, 5, 4], [-1, -1, 4]], [1, 0, 0],
            (int)BuiltInCategory.OST_Parts);
        var document = Document(view, wall, part);
        document.RawData.ViewHiddenCategories = new Dictionary<int, HashSet<int>> { [view.Id] = [(int)BuiltInCategory.OST_Parts] };

        var content = ElevationPrinter.Collect(document, "section", planeView: view, isDetail: detail,
            cropWindow: detail ? SheetComposer.CropContentRect(view.ViewCrop!) : null)!;

        Assert.Single(content.Faces);
    }

    [Theory]
    [InlineData(50)]
    [InlineData(100)]
    public void Collect_SkipsTheMeshOfASubcategoryTheViewHides(int scale)
    {
        // A pendant light: its solid stem prints, and its light distribution mesh is drawn in the Light Source
        // subcategory, which this view hides and the other view shows.
        const int style = 700, lightSource = (int)BuiltInCategory.OST_LightingFixtureSource;
        var view = SectionView(900, [0, 0, 0]);
        var other = SectionView(901, [0, 0, 0]);
        var lamp = QuadWall(600, [[-1, 0, 0], [-1, 1, 0], [-1, 1, 3], [-1, 0, 3]], [1, 0, 0],
            (int)BuiltInCategory.OST_LightingFixtures);
        lamp.Geometry!.Faces.Add(new GeoFace
        {
            Origin = [-1, 3, 0], XVector = [0, 1, 0], YVector = [0, 0, 1], Normal = [1, 0, 0],
            OuterVertices = [[-1, 3, 0], [-1, 6, 0], [-1, 6, 3]], PolygonMesh = true, PolyMeshStyle = style,
        });
        var document = Document(view, other, lamp);
        foreach (var section in new[] { view, other })
        {
            Add(section, BuiltInParameter.VIEW_SCALE, StorageType.Integer, scale);
            section.ViewCrop = new ViewCropFrame(0, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -5, -5, 8, 5, true);
        }
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id, other.Id };
        document.RawData.GraphicsStyles = new Dictionary<int, (int Material, int Category)> { [style] = (-1, lightSource) };
        document.RawData.ViewHiddenCategories = new Dictionary<int, HashSet<int>> { [view.Id] = [lightSource] };

        double Right(Element section) => ElevationPrinter.Collect(document, "section", planeView: section)!
            .Edges.Max(edge => Math.Max(edge.X1, edge.X2));

        Assert.Equal(1 * 304.8, Right(view), 6);
        Assert.Equal(6 * 304.8, Right(other), 6);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Collect_FineSectionKeepsTheExposedEndsOfASlopingWallEdge(bool detailCallout)
    {
        var view = SectionView(900, [0, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 50);
        view.ViewCrop = new ViewCropFrame(0, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -1, -1, 11, 8, true);
        var wall = QuadWall(600, [[-2, 0, 0], [-2, 10, 0], [-2, 10, 6], [-2, 0, 2]], [1, 0, 0]);
        var cover = QuadWall(601, [[-1, 3, 0], [-1, 7, 0], [-1, 7, 7], [-1, 3, 7]], [1, 0, 0]);
        cover.Geometry!.Faces[0].PlaneSurface = true;
        var document = Document(view, wall, cover);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        if (detailCallout)
        {
            view.SectionViewerId = 901;
            document.RawData.SectionViews = new Dictionary<int, (int, double, IReadOnlyList<double[]>?)>
            {
                [901] = (899, 0.02, null),
            };
        }

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;
        var slopes = content.Edges.Where(edge => Math.Abs(edge.Y1 - edge.Y2) > 0.1 && Math.Abs(edge.X1 - edge.X2) > 0.1)
            .Select(edge => (Left: Math.Min(edge.X1, edge.X2), Right: Math.Max(edge.X1, edge.X2)))
            .OrderBy(edge => edge.Left).ToArray();

        Assert.Equal(2, slopes.Length);
        Assert.Equal(0, slopes[0].Left, 5);
        Assert.Equal(3 * FeetToMillimetres, slopes[0].Right, 5);
        Assert.Equal(7 * FeetToMillimetres, slopes[1].Left, 5);
        Assert.Equal(10 * FeetToMillimetres, slopes[1].Right, 5);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Collect_CalloutClipsSlopingWallSpansWithTheirOriginalFaceDepths(bool reverse)
    {
        var view = SectionView(900, [0, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        view.ViewCrop = new ViewCropFrame(0, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -1, -1, 11, 8, true);
        view.SectionViewerId = 901;
        var wall = QuadWall(600, [[-4, 0, 0], [-4, 10, 0], [-4, 10, 6], [-4, 0, 2]], [1, 0, 0]);
        var cover = QuadWall(601, [[-1, 3, 0], [-1, 7, 0], [-1, 7, 7], [-1, 3, 7]], [1, 0, 0]);
        var pane = QuadWall(602, [[-2, 0, 0], [-2, 3, 0], [-2, 3, 7], [-2, 0, 7]], [1, 0, 0],
            (int)BuiltInCategory.OST_Windows);
        var glass = new Element { Id = 603, SerializedMaterialTransparency = 0.5 };
        cover.Geometry!.Faces[0].PlaneSurface = true;
        pane.Geometry!.Faces[0].PlaneSurface = true;
        pane.Geometry.Faces[0].RenderStyleId = glass.Id;
        Element[] elements = reverse ? [view, cover, pane, wall, glass] : [view, wall, pane, cover, glass];
        var document = Document(elements);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        document.RawData.SectionViews = new Dictionary<int, (int, double, IReadOnlyList<double[]>?)>
        {
            [901] = (899, 0.02, null),
        };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;
        var slope = Assert.Single(content.Edges, edge => Math.Abs(edge.X1 - edge.X2) > 0.1
            && Math.Abs(edge.Y1 - edge.Y2) > 0.1);
        Assert.Equal(7 * FeetToMillimetres, Math.Min(slope.X1, slope.X2), 5);
        Assert.Equal(10 * FeetToMillimetres, Math.Max(slope.X1, slope.X2), 5);
    }

    [Theory]
    [InlineData("section", 50, true, true, false, 1)]
    [InlineData("section", 50, false, true, false, 2)]
    [InlineData("section", 50, true, false, true, 1)]
    [InlineData("section", 50, true, false, false, 2)]
    [InlineData("section", 100, true, false, true, 1)]
    [InlineData("west", 100, false, false, true, 1)]
    [InlineData("west", 100, true, false, false, 2)]
    public void Collect_SkipsNonProjectGeometryWhenItsSourceIsKnown(string direction, int scale, bool exactTable,
        bool discovered, bool fillPattern, int faceCount)
    {
        var view = SectionView(900, [0, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, scale);
        view.ViewCrop = new ViewCropFrame(0, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -5, -5, 5, 5, true);
        var wall = QuadWall(600, [[-2, 0, 0], [-2, 4, 0], [-2, 4, 3], [-2, 0, 3]], [1, 0, 0]);
        var overlay = QuadWall(601, [[-1, -1, -1], [-1, 5, -1], [-1, 5, 4], [-1, -1, 4]], [1, 0, 0],
            fillPattern ? (int)BuiltInCategory.OST_Lines : (int)BuiltInCategory.OST_GenericModel);
        overlay.IsDiscovered = discovered;
        overlay.NativeRootClassName = fillPattern ? "FillPatternElem" : null;
        var document = Document(view, wall, overlay);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        document.RawData.ElemTableIsExact = exactTable;

        var content = ElevationPrinter.Collect(document, direction, planeView: view)!;

        Assert.Equal(faceCount, content.Faces.Count);
        Assert.Equal(faceCount == 1, content.Edges.Any(edge => edge.CategoryId == wall.CategoryId));
    }

    [Theory]
    [InlineData(true, false, 1)]
    [InlineData(true, true, 2)]
    [InlineData(false, false, 2)]
    public void Collect_UsesTheResolvedOccurrenceInsteadOfItsExtrusionDefinition(
        bool exactTable, bool unresolved, int faceCount)
    {
        var view = SectionView(900, [0, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        var definition = QuadWall(600, [[-1, 0, 0], [-1, 2, 0], [-1, 2, 3], [-1, 0, 3]], [1, 0, 0],
            (int)BuiltInCategory.OST_Materials);
        definition.SerializedOwnElementClassId = 1499; // ExtrusionElem
        definition.SerializedOwningElementId = 601;
        var family = new Element { Id = 601, SerializedOwnElementClassId = 1772, SerializedOwningElementId = 602 };
        var symbol = new Element { Id = 602, SerializedOwnElementClassId = 1829, SerializedOwningElementId = 603 };
        var placed = QuadWall(603, [[-1, 4, 0], [-1, 6, 0], [-1, 6, 3], [-1, 4, 3]], [1, 0, 0],
            (int)BuiltInCategory.OST_Furniture);
        placed.SerializedOwnElementClassId = 1794; // FamilyInstance
        placed.TypeId = symbol.Id;
        placed.Geometry!.UnresolvedSymbol = unresolved;
        var document = Document(view, definition, family, symbol, placed);
        document.RawData.ElemTableIsExact = exactTable;

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        Assert.Equal(faceCount, content.Faces.Count);
        Assert.Contains(content.Faces, face => face.Points.All(point => point.X >= 4 * FeetToMillimetres));
    }

    [Theory]
    [InlineData(true, true, "Family", 1)]
    [InlineData(true, false, "Family", 2)]
    [InlineData(true, true, "FamilyInstance", 2)]
    [InlineData(false, true, "Family", 1)]
    [InlineData(false, false, "Family", 2)]
    [InlineData(false, true, "FamilyInstance", 2)]
    public void Collect_DrawsWallPlacementsWithVerifiedFamilyOwnership(
        bool detailSection, bool exactTable, string ownerClass, int faceCount)
    {
        var view = SectionView(900, [0, 0, 0]);
        int scale = detailSection ? 20 : 100;
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, scale);
        var placed = QuadWall(600, [[-2, 0, 0], [-2, 4, 0], [-2, 4, 3], [-2, 0, 3]], [1, 0, 0]);
        var nested = QuadWall(601, [[-1, 0, 0], [-1, 4, 0], [-1, 4, 4], [-1, 0, 4]], [1, 0, 0]);
        var owner = new Element { Id = 602, NativeRootClassName = ownerClass, NativeRootClassChain = [ownerClass] };
        nested.SerializedOwningElementId = owner.Id;
        var document = Document(view, placed, nested, owner);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        document.RawData.ElemTableIsExact = exactTable;

        var content = ElevationPrinter.Collect(document, detailSection ? "section" : "east", planeView: view,
            isDetail: detailSection, cropWindow: (-500, -500, 1500, 1500), viewportScale: scale)!;

        Assert.Equal(faceCount, content.Faces.Count);
        Assert.Equal(faceCount == 1 ? 3 : 4, content.Faces.Max(face => face.Points.Max(point => point.Y)) / FeetToMillimetres, 6);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Collect_KeepsTheNearestVisibleCoincidentTreadInOverviewSection(bool covered)
    {
        var view = new Element
        {
            Id = 900, ViewOrigin = [0, 0, 0], ViewDirection = [0, 1, 0],
            ViewHorizontalDirection = [1, 0, 0], ViewVerticalDirection = [0, 0, 1],
        };
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        int stair = (int)BuiltInCategory.OST_Stairs;
        Element Tread(int id, double depth) => QuadWall(id,
            [[0, depth, 1], [4, depth, 1], [4, depth, 2], [0, depth, 2]], [0, -1, 0], stair);
        var close = Tread(603, 2);
        var middle = Tread(602, 4);
        var far = Tread(601, 6);
        var wall = QuadWall(604, [[-1, 1, 0], [5, 1, 0], [5, 1, 3], [-1, 1, 3]], [0, -1, 0]);
        var document = covered ? Document(view, far, middle, close, wall) : Document(view, far, middle, close);

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;
        var projected = content.Edges.Where(edge => edge.CategoryId == stair && !edge.IsCut
            && Math.Abs(edge.Y1 - 2 * FeetToMillimetres) < 1e-6 && Math.Abs(edge.Y2 - edge.Y1) < 1e-6);
        if (covered)
        {
            Assert.Empty(projected);
            return;
        }
        var visible = Assert.Single(projected);
        Assert.Equal(2 * FeetToMillimetres, visible.MidDepth, 6);
        Assert.Equal(4 * FeetToMillimetres, Math.Abs(visible.X2 - visible.X1), 6);
    }

    [Theory]
    [InlineData(BuiltInCategory.OST_Walls)]
    [InlineData(BuiltInCategory.OST_Stairs)]
    public void Collect_UsesLocalDepthForAnObliqueTreadOccluder(BuiltInCategory category)
    {
        var view = new Element
        {
            Id = 900, ViewOrigin = [0, 0, 0], ViewDirection = [0, 1, 0],
            ViewHorizontalDirection = [1, 0, 0], ViewVerticalDirection = [0, 0, 1],
        };
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        var blocker = QuadWall(601, [[0, -1, 0], [4, 3, 0], [4, 3, 3], [0, -1, 3]], [1, -1, 0], (int)category);
        blocker.Geometry!.Faces[0].PlaneSurface = true;
        int stair = (int)(category == BuiltInCategory.OST_Stairs ? BuiltInCategory.OST_StairsRuns : BuiltInCategory.OST_Stairs);
        Element Tread(int id, double left, double right) => QuadWall(id,
            [[left, 1.6, 1], [right, 1.6, 1], [right, 1.6, 2], [left, 1.6, 2]], [0, -1, 0], stair);
        var hidden = Tread(602, 1.2, 2);
        var exposed = Tread(603, 3, 3.8);
        if (category == BuiltInCategory.OST_Stairs)
            hidden.SerializedOwningElementId = exposed.SerializedOwningElementId = blocker.Id;
        var document = Document(view, blocker, hidden, exposed);

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;
        var top = Assert.Single(content.Edges, edge => edge.CategoryId == stair
            && Math.Abs(edge.Y1 - 2 * FeetToMillimetres) < 1e-6 && Math.Abs(edge.Y2 - edge.Y1) < 1e-6);
        Assert.Equal(3 * FeetToMillimetres, Math.Min(top.X1, top.X2), 6);
        Assert.Equal(3.8 * FeetToMillimetres, Math.Max(top.X1, top.X2), 6);
    }

    [Theory]
    [InlineData(4.0)]
    [InlineData(1.125)]
    public void Collect_ClipsThePortionOfAVisibleSectionEdgeBehindAStair(double edgeEnd)
    {
        var view = SectionView(900, [0, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        var tread = QuadWall(600, [[-1, 0, 0], [-1, 1, 0], [-1, 1, 3], [-1, 0, 3]], [1, 0, 0],
            (int)BuiltInCategory.OST_StairsTrisers);
        tread.Geometry!.Faces[0].PlaneSurface = true;
        var behind = QuadWall(601, [[-3, 0.5, 1], [-3, edgeEnd, 1], [-3, edgeEnd, 2], [-3, 0.5, 2]], [1, 0, 0],
            (int)BuiltInCategory.OST_Furniture);
        var document = Document(view, tread, behind);

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;
        var edges = content.Edges.Where(edge => edge.CategoryId == behind.CategoryId).ToList();

        Assert.Equal(3, edges.Count);
        Assert.All(edges, edge => Assert.True(Math.Min(edge.X1, edge.X2) >= FeetToMillimetres - 1e-6));
        Assert.Equal(2, edges.Count(edge => Math.Abs(Math.Min(edge.X1, edge.X2) - FeetToMillimetres) < 1e-6));
    }

    [Theory]
    [InlineData(BuiltInCategory.OST_Viewports, false)]
    [InlineData(BuiltInCategory.OST_Constraints, true)]
    [InlineData(BuiltInCategory.OST_CLines, true)]
    public void Collect_SectionOmitsAnnotationMeshes(BuiltInCategory category, bool discovered)
    {
        var view = SectionView(900, [0, 0, 0]);
        var wall = QuadWall(600, [[-2, 0, 0], [-2, 4, 0], [-2, 4, 3], [-2, 0, 3]], [1, 0, 0]);
        var annotation = QuadWall(601, [[-1, -1, -1], [-1, 5, -1], [-1, 5, 4], [-1, -1, 4]],
            [1, 0, 0], (int)category);
        annotation.IsDiscovered = discovered;

        var content = ElevationPrinter.Collect(Document(view, wall, annotation), "section", planeView: view)!;
        Assert.Single(content.Faces);
        Assert.Equal(4, content.Edges.Count);
        Assert.All(content.Edges, edge => Assert.Equal(wall.CategoryId, edge.CategoryId));
    }

    [Fact]
    public void Collect_SectionKeepsNearerCoincidentSkylightFrame()
    {
        var view = SectionView(900, [0, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 50);
        var roof = QuadWall(600, [[-8, 0, 0], [-8, 4, 0], [-8, 4, 3], [-8, 0, 3]],
            [1, 0, 0], (int)BuiltInCategory.OST_Roofs);
        var skylight = QuadWall(601, [[-5, 1, 1], [-5, 2, 1], [-5, 2, 2], [-5, 1, 2]],
            [1, 0, 0], (int)BuiltInCategory.OST_Windows);
        skylight.SerializedHostId = roof.Id;
        skylight.Geometry!.Faces.Add(QuadWall(602, [[-1, 1, 1], [-1, 2, 1], [-1, 2, 2], [-1, 1, 2]],
            [1, 0, 0]).Geometry!.Faces[0]);

        var content = ElevationPrinter.Collect(Document(view, roof, skylight), "section", planeView: view)!;
        var edges = content.Edges.Where(edge => edge.CategoryId == skylight.CategoryId).ToList();
        Assert.Equal(4, edges.Count);
        Assert.All(edges, edge => Assert.Equal(FeetToMillimetres, edge.MidDepth, 6));
    }

    [Fact]
    public void Collect_RectangularWallOpeningDoesNotCoverProjectedEquipment()
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        var equipment = QuadWall(901, [[7, 0, 0], [7, 2, 0], [7, 2, 2], [7, 0, 2]], [1, 0, 0],
            (int)BuiltInCategory.OST_SpecialityEquipment);
        var opening = QuadWall(902, [[9, -1, -1], [9, 3, -1], [9, 3, 3], [9, -1, 3]], [1, 0, 0],
            (int)BuiltInCategory.OST_SWallRectOpening);
        var document = Document(view, equipment, opening);

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        Assert.Single(content.Faces);
        Assert.Equal(4, content.Edges.Count);
        Assert.All(content.Edges, edge => Assert.Equal(equipment.CategoryId, edge.CategoryId));
    }

    [Theory]
    [InlineData(true, true, 0, false, true)]
    [InlineData(false, true, 0, false, false)]
    [InlineData(true, false, 0, false, false)]
    [InlineData(true, true, 100, false, false)]
    [InlineData(true, true, 0, true, false)]
    public void Collect_LitOverviewSectionFillsSavedWindowGlass(bool ambient, bool glassStyle,
        int transparency, bool hidden, bool filled)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -3, -3, 6, 7, true);
        var window = QuadWall(901, [[8, 0, 0], [8, 2, 0], [8, 2, 2], [8, 0, 2]], [1, 0, 0],
            (int)BuiltInCategory.OST_Windows);
        var pane = Assert.Single(window.Geometry!.Faces);
        pane.PlaneSurface = true;
        pane.GeometryStyle = 902;
        var frame = QuadWall(903, [[9, -1, -1], [9, 3, -1], [9, 3, 3], [9, -1, 3]], [1, 0, 0])
            .Geometry!.Faces[0];
        frame.PlaneSurface = true;
        frame.InnerVertices = [[[9, 0, 0], [9, 0, 2], [9, 2, 2], [9, 2, 0]]];
        window.Geometry.Faces.Add(frame);
        window.SerializedHostId = 904;
        view.SectionDisplay = new ViewModelDisplay(1, true, true, 0)
        {
            ElementTransparency = new Dictionary<int, int> { [window.Id] = transparency },
        };
        var document = Document(view, window);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        document.RawData.OpaqueViewsWithSurfacePatterns = new HashSet<int> { view.Id };
        document.RawData.GraphicsStyles = new Dictionary<int, (int Material, int Category)>
        {
            [pane.GeometryStyle] = (-1, (int)(glassStyle
                ? BuiltInCategory.OST_WindowsGlassProjection : BuiltInCategory.OST_Windows)),
        };
        if (ambient) document.RawData.ViewAmbientLight = new Dictionary<int, double> { [view.Id] = 0.8 };
        if (hidden) document.RawData.ViewHiddenCategories = new Dictionary<int, HashSet<int>>
        {
            [view.Id] = [(int)BuiltInCategory.OST_WindowsGlassProjection],
        };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        var paneRing = Assert.Single(content.Faces, face => face.Points.Min(p => p.X) == 0).Points;
        var frameRing = Assert.Single(content.Faces, face => face.Points.Min(p => p.X) < 0).Points;
        Assert.Equal(filled ? 253 / 255d : null, content.FaceFills?.GetValueOrDefault(paneRing));
        Assert.Equal(ambient && transparency == 0 && !hidden, content.FaceOpenings?.ContainsKey(frameRing) == true);
    }

    [Theory]
    [InlineData(50, 0, false)]
    [InlineData(50, 80, true)]
    [InlineData(100, 0, false)]
    [InlineData(100, 80, true)]
    public void Collect_SectionShowsSkylightFrameThroughGlazing(int scale, double transparency, bool visible)
    {
        var view = SectionView(900, [0, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, scale);
        var roof = QuadWall(600, [[-8, 0, 0], [-8, 4, 0], [-8, 4, 4], [-8, 0, 4]],
            [1, 0, 0], (int)BuiltInCategory.OST_Roofs);
        var skylight = QuadWall(601, [[-2, 1, 1], [-2, 2, 1], [-2, 2, 2], [-2, 1, 2]],
            [1, 0, 0], (int)BuiltInCategory.OST_Windows);
        skylight.SerializedHostId = roof.Id;
        var pane = QuadWall(602, [[-1, 0, 0], [-1, 3, 0], [-1, 3, 3], [-1, 0, 3]],
            [1, 0, 0]).Geometry!.Faces[0];
        var material = new Element { Id = 603, SerializedMaterialTransparency = transparency };
        pane.PlaneSurface = true;
        pane.RenderStyleId = material.Id;
        skylight.Geometry!.Faces.Add(pane);
        var document = Document(view, roof, skylight, material);
        if (scale == 100) document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;
        Assert.Equal(visible ? 4 : 0, content.Edges.Count(edge => edge.CategoryId == skylight.CategoryId
            && Math.Abs(edge.MidDepth - 2 * FeetToMillimetres) < 1e-6));
    }

    [Theory]
    [InlineData(50, 4)]
    [InlineData(100, 0)]
    public void Collect_OverviewSectionHidesFrameBehindCutSkylightGlazing(int scale, int visibleEdges)
    {
        var view = SectionView(900, [0, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, scale);
        var roof = QuadWall(600, [[-8, 0, 0], [-8, 4, 0], [-8, 4, 4], [-8, 0, 4]],
            [1, 0, 0], (int)BuiltInCategory.OST_Roofs);
        var skylight = QuadWall(601, [[-2, 1, 2], [-2, 2, 2], [-2, 2, 2.5], [-2, 1, 2.5]],
            [1, 0, 0], (int)BuiltInCategory.OST_Windows);
        skylight.SerializedHostId = roof.Id;
        var glass = new Element { Id = 603, SerializedMaterialTransparency = 80 };
        var pane = QuadWall(602, [[1, 0, 0], [1, 3, 0], [-1, 3, 3], [-1, 0, 3]],
            [3 / Math.Sqrt(13), 0, 2 / Math.Sqrt(13)]).Geometry!.Faces[0];
        pane.PlaneSurface = true;
        pane.RenderStyleId = glass.Id;
        skylight.Geometry!.Faces.Add(pane);
        var document = Document(view, roof, skylight, glass);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        Assert.Equal(visibleEdges, content.Edges.Count(edge => edge.CategoryId == skylight.CategoryId
            && Math.Abs(edge.MidDepth - 2 * FeetToMillimetres) < 1e-6));
    }

    [Fact]
    public void Collect_SectionKeepsSkylightGlazingEdgeAlongBevelBoundary()
    {
        var view = SectionView(900, [0, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        var roof = QuadWall(600, [[-8, 0, 0], [-8, 4, 0], [-8, 4, 4], [-8, 0, 4]],
            [1, 0, 0], (int)BuiltInCategory.OST_Roofs);
        var skylight = QuadWall(601, [[-2, 1, 1], [-2, 2, 1], [-2, 2, 2], [-2, 1, 2]],
            [1, 0, 0], (int)BuiltInCategory.OST_Windows);
        skylight.SerializedHostId = roof.Id;
        var glass = new Element { Id = 603, SerializedMaterialTransparency = 80 };
        skylight.Geometry!.Faces[0].PlaneSurface = true;
        skylight.Geometry.Faces[0].RenderStyleId = glass.Id;
        var bevel = QuadWall(602, [[-1, 0, 0], [-1, 2, 0], [-0.5, 2, 3], [-0.5, 0, 3]],
            [6 / Math.Sqrt(37), 0, -1 / Math.Sqrt(37)]).Geometry!.Faces[0];
        bevel.PlaneSurface = true;
        skylight.Geometry.Faces.Add(bevel);
        var document = Document(view, roof, skylight, glass);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        var jamb = Assert.Single(content.Edges, edge => edge.CategoryId == skylight.CategoryId
            && Math.Abs(edge.MidDepth - 2 * FeetToMillimetres) < 1e-6);
        Assert.Equal(2 * FeetToMillimetres, jamb.X1, 6);
        Assert.Equal(jamb.X1, jamb.X2, 6);
        Assert.Equal(FeetToMillimetres, Math.Abs(jamb.Y1 - jamb.Y2), 6);
    }

    [Theory]
    [InlineData(0, 4)]
    [InlineData(0.25, 8)]
    public void Collect_ElevationHidesCoveredSkylightFrameWhenGlazingIsEdgeOn(double slope, int visibleEdges)
    {
        var roof = QuadWall(600, [[0, 4, 0], [4, 4, 0], [4, 4, 4], [0, 4, 4]],
            [0, 1, 0], (int)BuiltInCategory.OST_Roofs);
        var skylight = QuadWall(601, [[1, 2, 1], [2, 2, 1], [2, 2, 2], [1, 2, 2]],
            [0, 1, 0], (int)BuiltInCategory.OST_Windows);
        skylight.SerializedHostId = roof.Id;
        var frame = QuadWall(602, [[0, 1, 0], [3, 1, 0], [3, 1, 3], [0, 1, 3]],
            [0, 1, 0]).Geometry!.Faces[0];
        frame.PlaneSurface = true;
        skylight.Geometry!.Faces.Add(frame);
        var glass = new Element { Id = 603, SerializedMaterialTransparency = 80 };
        var normalLength = Math.Sqrt(1.25 + slope * slope);
        var pane = QuadWall(604,
            [[1, 1.2, 1.25], [2, 1.2, 1.75], [2, 1.8, 1.75 + 0.6 * slope], [1, 1.8, 1.25 + 0.6 * slope]],
            [-0.5 / normalLength, -slope / normalLength, 1 / normalLength]).Geometry!.Faces[0];
        pane.PlaneSurface = true;
        pane.RenderStyleId = glass.Id;
        skylight.Geometry.Faces.Add(pane);

        var content = ElevationPrinter.Collect(Document(roof, skylight, glass), "south")!;

        Assert.Equal(visibleEdges, content.Edges.Count(edge => edge.CategoryId == skylight.CategoryId));
    }

    [Fact]
    public void Collect_KeepsWindowFrameBehindItsOwnFace()
    {
        var glazing = QuadWall(601, [[0, 0, 0], [4, 0, 0], [4, 0, 3], [0, 0, 3]],
            [0, 1, 0], (int)BuiltInCategory.OST_Windows);
        var frame = QuadWall(602, [[1, 1, 1], [2, 1, 1], [2, 1, 2], [1, 1, 2]], [0, 1, 0]);
        glazing.Geometry!.Faces!.Add(frame.Geometry!.Faces![0]);

        var content = ElevationPrinter.Collect(Document(glazing), "south")!;

        Assert.Equal(8, content.Edges.Count);
    }

    [SkippableFact]
    public void SampleFile_DetailKeepsItsLevelRows()
    {
        // A crop-drawn detail keeps the levels whose height falls in its crop: the reference details draw
        // their own level rows with markers (Typ. Wall Section shows all six), clipped to the crop at draw
        // time. Window-only details (no file crop) still drop them.
        string? path = TestFiles.TryFind("Test_2022.rvt") ?? TestFiles.TryFind("rac_basic_sample_project.rvt");
        if (path == null) throw new SkipException("Private fixture 'Test_2022.rvt' is not available.");
        var document = RvtDocument.Open(path);
        var view = document.Elements.FirstOrDefault(e => e.CategoryId == (int)BuiltInCategory.OST_Views
            && e.Name == "Typical Wall Roof Connection");
        Assert.NotNull(view);
        if (view!.ViewCrop is not { Active: true } crop)
            throw new SkipException("The sample's detail has no active crop.");

        var content = ElevationPrinter.Collect(document, "section", false, view,
            isDetail: true, cropWindow: SheetComposer.CropContentRect(crop));

        Assert.NotNull(content);
        Assert.Contains(content!.Levels, level => level.Label == "Roof Line" && level.Y == 6000);
    }

    [Fact]
    public void DrawContent_WritesTheProjectedPolygons()
    {
        var document = Document(WallWithFace(600));
        var content = ElevationPrinter.Collect(document, "south")!;
        var pdf = new PdfDocument();
        PdfPage page = pdf.AddPage(PdfPageSize.A1.Landscape);

        ElevationPrinter.DrawContent(page, content, 100, 10, 10);
        using var stream = new MemoryStream();
        pdf.Save(stream);
        string text = PdfTestContent.Read(stream.ToArray());

        // The face fills without stroking its loop ("f"); the shared edge set inks the outline (" l ").
        // A single quad face keeps its four boundary edges.
        Assert.Contains(" l ", text);
        Assert.Contains(" f\n", text);
        Assert.Equal(4, content.Edges.Count);
    }

    [Fact]
    public void Collect_RemovesTheSharedDiagonalOfCoplanarFaces()
    {
        // Two side-by-side quads in one plane: the shared edge is interior triangulation, not inked.
        var document = Document(
            QuadWall(600, [[0, 0, 0], [4, 0, 0], [4, 0, 3], [0, 0, 3]], [0, 1, 0]),
            QuadWall(601, [[4, 0, 0], [8, 0, 0], [8, 0, 3], [4, 0, 3]], [0, 1, 0]));

        var content = ElevationPrinter.Collect(document, "south")!;

        Assert.Equal(2, content.Faces.Count);
        Assert.Equal(6, content.Edges.Count);
    }

    [Theory]
    [InlineData((int)BuiltInCategory.OST_Floors, (int)BuiltInCategory.OST_Walls, true)]
    [InlineData((int)BuiltInCategory.OST_Floors, (int)BuiltInCategory.OST_EdgeSlab, false)]
    [InlineData((int)BuiltInCategory.OST_StructuralFoundation, (int)BuiltInCategory.OST_EdgeSlab, false)]
    public void Collect_InksTheSeamOfCoplanarFacesOfTwoCategories(int lowerCategory, int upperCategory, bool seam)
    {
        // A slab side flush with the wall above it, as the jamb of a floor opening along a shaft wall: two surfaces in
        // one plane, so the seam between them is inked. A slab edge along its floor or foundation slab joins it and
        // leaves none.
        var document = Document(
            QuadWall(602, [[0, 0, 0], [4, 0, 0], [4, 0, 1], [0, 0, 1]], [0, 1, 0], category: lowerCategory),
            QuadWall(603, [[0, 0, 1], [4, 0, 1], [4, 0, 4], [0, 0, 4]], [0, 1, 0], category: upperCategory));

        var content = ElevationPrinter.Collect(document, "south")!;

        Assert.Equal(seam ? 7 : 6, content.Edges.Count);
        Assert.Equal(seam, content.Edges.Any(edge => Math.Abs(edge.Y1 - FeetToMillimetres) < 1e-6
            && Math.Abs(edge.Y2 - FeetToMillimetres) < 1e-6 && Math.Abs(edge.X1 - edge.X2) > 1));
    }

    [Theory]
    [InlineData(9, -1)]
    [InlineData(7, 4)]
    public void Collect_KeepsTheUncoveredSpanOfAWallEdgeInAnOpaqueDetail(double coverDepth, double visibleEnd)
    {
        var view = SectionView(610, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        var wall = QuadWall(611, [[8, -4, 2], [8, 4, 2], [8, 4, 5], [8, -4, 5]], [1, 0, 0]);
        var cover = QuadWall(612,
            [[coverDepth, -1, 3], [coverDepth, 4, 3], [coverDepth, 4, 6], [coverDepth, -1, 6]], [1, 0, 0]);
        var document = Document(view, wall, cover);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };

        var content = Assert.IsType<ElevationPrinter.ElevationContent>(ElevationPrinter.Collect(document, "section",
            planeView: view, isDetail: true, cropWindow: (-1600, 0, 1600, 2300), viewportScale: 20));

        var edge = Assert.Single(content.Edges, edge =>
            Math.Abs(edge.Y1 - 5 * FeetToMillimetres) < 1e-6 && Math.Abs(edge.Y1 - edge.Y2) < 1e-6);
        Assert.Equal(-4 * FeetToMillimetres, Math.Min(edge.X1, edge.X2), 6);
        Assert.Equal(visibleEnd * FeetToMillimetres, Math.Max(edge.X1, edge.X2), 6);
    }

    [Fact]
    public void Collect_KeepsTheExposedEdgeOfOverlappingObliqueWallsInAnOpaqueDetail()
    {
        var view = SectionView(620, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        var wall = QuadWall(621, [[8.8, -4, 2], [7.2, 4, 2], [7.2, 4, 5], [8.8, -4, 5]], [1, 0.2, 0]);
        var overlap = QuadWall(622, [[8.8, -4, 1], [7.4, 3, 1], [7.4, 3, 5], [8.8, -4, 5]], [1, 0.2, 0]);
        var cover = QuadWall(623, [[9.5, -1, 3], [9.5, 4, 3], [9.5, 4, 6], [9.5, -1, 6]], [1, 0, 0]);
        var document = Document(view, wall, overlap, cover);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };

        var content = Assert.IsType<ElevationPrinter.ElevationContent>(ElevationPrinter.Collect(document, "section",
            planeView: view, isDetail: true, cropWindow: (-1600, 0, 1600, 2300), viewportScale: 20));

        var edge = Assert.Single(content.Edges, edge =>
            Math.Abs(edge.Y1 - 5 * FeetToMillimetres) < 1e-6 && Math.Abs(edge.Y1 - edge.Y2) < 1e-6);
        Assert.Equal(-4 * FeetToMillimetres, Math.Min(edge.X1, edge.X2), 6);
        Assert.Equal(-FeetToMillimetres, Math.Max(edge.X1, edge.X2), 6);
    }

    [Theory]
    [InlineData(BuiltInCategory.OST_Walls, 8, true)]
    [InlineData(BuiltInCategory.OST_Walls, 7.2, false)]
    [InlineData(BuiltInCategory.OST_Floors, 8, true)]
    [InlineData(BuiltInCategory.OST_Floors, 7.2, false)]
    [InlineData(BuiltInCategory.OST_Stairs, 8, true)]
    [InlineData(BuiltInCategory.OST_Stairs, 7.2, false)]
    public void Collect_ResolvesTheDepthOfAnObliqueDetailOccluder(
        BuiltInCategory coverCategory, double frameDepth, bool visible)
    {
        var view = SectionView(630, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        var cover = QuadWall(631, [[8.8, -4, 0], [7.2, 4, 0], [7.2, 4, 5], [8.8, -4, 5]],
            [1, 0.2, 0], (int)coverCategory);
        var frame = QuadWall(632, [[frameDepth, 1.5, 1], [frameDepth, 2.5, 1],
            [frameDepth, 2.5, 4], [frameDepth, 1.5, 4]], [1, 0, 0],
            (int)BuiltInCategory.OST_CurtainWallMullions);
        var document = Document(view, cover, frame);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };

        var content = ElevationPrinter.Collect(document, "section", planeView: view,
            isDetail: true, cropWindow: (-1400, -100, 1400, 1650), viewportScale: 20)!;

        Assert.Equal(visible ? 4 : 0, content.Edges.Count(edge => edge.CategoryId == frame.CategoryId));
    }

    [Fact]
    public void Collect_KeepsTheVisibleStairOutlineAtCoincidentScreenCoordinates()
    {
        var view = SectionView(640, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        var far = QuadWall(641, [[7, 0, 1], [7, 2, 1], [7, 2, 3], [7, 0, 3]], [1, 0, 0],
            (int)BuiltInCategory.OST_StairsRuns);
        var near = QuadWall(642, [[8, 0, 1], [8, 2, 1], [8, 2, 3], [8, 0, 3]], [1, 0, 0],
            (int)BuiltInCategory.OST_StairsRuns);
        var wall = QuadWall(643, [[7.5, -1, 0], [7.5, 3, 0], [7.5, 3, 4], [7.5, -1, 4]], [1, 0, 0]);
        var document = Document(view, far, near, wall);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };

        var content = ElevationPrinter.Collect(document, "section", planeView: view,
            isDetail: true, cropWindow: (-400, -100, 1000, 1300), viewportScale: 20)!;

        var outlines = content.Edges.Where(edge => edge.CategoryId == near.CategoryId).ToList();
        Assert.Equal(4, outlines.Count);
        Assert.All(outlines, edge => Assert.Equal(-8 * FeetToMillimetres, edge.MidDepth, 6));
    }

    [Fact]
    public void Collect_KeepsTheCreaseBetweenDifferentPlanes()
    {
        // Two quads sharing an edge at 45 degrees: the crease is drawn once, not twice and not removed --
        // but the leaning-back sides hide on the silhouette of the front wall, leaving its four segments.
        var document = Document(
            QuadWall(600, [[0, 0, 0], [4, 0, 0], [4, 0, 3], [0, 0, 3]], [0, 1, 0]),
            QuadWall(601, [[0, 0, 0], [4, 0, 0], [4, 1, 1], [0, 1, 1]], [0, -0.7071, 0.7071]));

        var content = ElevationPrinter.Collect(document, "south")!;

        Assert.Equal(2, content.Faces.Count);
        Assert.Equal(4, content.Edges.Count);
    }

    // The point that lands at (a, b) on the sheet at depth c, all in feet. In "south" a, b and c are x, z and y.
    // The stand-in for a 3D view is seen from above its south west corner.
    private static double[] InView(string direction, double a, double b, double c)
    {
        if (direction != "iso") return [a, c, b];
        double[] right = [0.7071068, -0.7071068, 0], up = [0.4082483, 0.4082483, 0.8164966],
            forward = [0.5773503, 0.5773503, -0.5773503];
        return [.. Enumerable.Range(0, 3).Select(i => a * right[i] + b * up[i] + c * forward[i])];
    }

    // A flat face from (left, bottom) to (right, top), turned to the viewer; its sides may differ in depth.
    private static Element Panel(int id, double left, double right, double bottom, double top,
        double leftAway, double rightAway, BuiltInCategory category = BuiltInCategory.OST_Walls,
        string direction = "south")
    {
        double[][] corners = [InView(direction, left, bottom, leftAway), InView(direction, right, bottom, rightAway),
            InView(direction, right, top, rightAway), InView(direction, left, top, leftAway)];
        double[] u = [.. Enumerable.Range(0, 3).Select(i => corners[1][i] - corners[0][i])];
        double[] w = [.. Enumerable.Range(0, 3).Select(i => corners[3][i] - corners[0][i])];
        double[] n = [u[1] * w[2] - u[2] * w[1], u[2] * w[0] - u[0] * w[2], u[0] * w[1] - u[1] * w[0]];
        double length = Math.Sqrt(n.Sum(x => x * x));
        var panel = QuadWall(id, corners, [.. n.Select(x => x / length)], (int)category);
        panel.Geometry!.Faces[0].PlaneSurface = true;
        return panel;
    }

    // The stretches, in feet across the sheet, that a category inks level at one height.
    private static List<(double From, double To)> LevelSpans(ElevationPrinter.ElevationContent content,
        BuiltInCategory category, double height) =>
        content.Edges.Where(edge => edge.CategoryId == (int)category
                && Math.Abs(edge.Y1 - height * FeetToMillimetres) < 0.01
                && Math.Abs(edge.Y2 - height * FeetToMillimetres) < 0.01)
            .Select(edge => (From: Math.Round(Math.Min(edge.X1, edge.X2) / FeetToMillimetres, 3),
                To: Math.Round(Math.Max(edge.X1, edge.X2) / FeetToMillimetres, 3)))
            .Order().ToList();

    [Theory]
    [InlineData(3.0)]
    [InlineData(2 - 0.3 / FeetToMillimetres)] // the strip's top runs along the upper edge, 0.3 mm under it
    public void Collect_ANearerStripHidesOnlyTheStretchItCovers(double stripTop)
    {
        const BuiltInCategory category = BuiltInCategory.OST_GenericModel;
        var rear = Panel(901, 0, 10, 1, 2, 0, 0, category);
        var strip = Panel(902, 4, 6, 0, stripTop, -2, -2);

        var content = ElevationPrinter.Collect(Document(rear, strip), "south")!;

        var expected = new List<(double, double)> { (0, 4), (6, 10) };
        Assert.Equal(expected, LevelSpans(content, category, 1));
        Assert.Equal(expected, LevelSpans(content, category, 2));
    }

    [Theory]
    [InlineData("south")]
    [InlineData("iso")] // the stand-in for a 3D view hides lines the same way
    public void Collect_PrintsBothStretchesOfAnEdgeBesideAStripOverItsMiddle(string direction)
    {
        const BuiltInCategory category = BuiltInCategory.OST_GenericModel;
        var rear = Panel(901, 0, 10, 1, 2, 0, 0, category, direction);
        var strip = Panel(902, 4, 6, 0, 3, -2, -2, direction: direction);

        var content = ElevationPrinter.Collect(Document(rear, strip), direction)!;

        var expected = new List<(double, double)> { (0, 4), (6, 10) };
        Assert.Equal(expected, LevelSpans(content, category, 1));
        Assert.Equal(expected, LevelSpans(content, category, 2));
    }

    [Fact]
    public void Collect_LooksDownOnTheModelFromTheSouthWestInTheStandInFor3D()
    {
        // A level square: seen from above, its south west corner is the lowest on the sheet and the north east one
        // the highest, with the south east corner to the right.
        var floor = QuadWall(901, [[0, 0, 0], [10, 0, 0], [10, 10, 0], [0, 10, 0]], [0, 0, 1],
            (int)BuiltInCategory.OST_Floors);

        var corners = ElevationPrinter.Collect(Document(floor), "iso")!.Edges
            .SelectMany(edge => new[] { (X: edge.X1, Y: edge.Y1), (X: edge.X2, Y: edge.Y2) })
            .Select(point => (X: Math.Round(point.X / FeetToMillimetres, 3) + 0.0,
                Y: Math.Round(point.Y / FeetToMillimetres, 3) + 0.0))
            .Distinct().Order().ToList();

        Assert.Equal(new[] { (-7.071, 4.082), (0.0, 0.0), (0.0, 8.165), (7.071, 4.082) }, corners);
    }

    [Fact]
    public void Collect_HidesWhatStandsStraightBehindInTheStandInFor3D()
    {
        // Two panels square to the view, the small one 20 ft straight behind the middle of the large one.
        var front = Panel(901, -5, 5, -5, 5, 0, 0, direction: "iso");
        var rear = Panel(902, -1, 1, -1, 1, 20, 20, BuiltInCategory.OST_GenericModel, "iso");

        var content = ElevationPrinter.Collect(Document(front, rear), "iso")!;

        Assert.Contains(content.Edges, edge => edge.CategoryId == (int)BuiltInCategory.OST_Walls);
        Assert.DoesNotContain(content.Edges, edge => edge.CategoryId == (int)BuiltInCategory.OST_GenericModel);
    }

    [Fact]
    public void Collect_ShowsTheStretchOfAnEdgeSeenThroughAnOpeningOfANearerWall()
    {
        const BuiltInCategory category = BuiltInCategory.OST_GenericModel;
        var rear = Panel(901, 0, 10, 1, 2, 0, 0, category);
        var wall = Panel(902, -1, 11, 0, 3, -2, -2);
        wall.Geometry!.Faces[0].InnerVertices =
        [
            [InView("south", 4, 0.5, -2), InView("south", 6, 0.5, -2), InView("south", 6, 2.5, -2),
                InView("south", 4, 2.5, -2)],
        ];

        var content = ElevationPrinter.Collect(Document(rear, wall), "south")!;

        var expected = new List<(double, double)> { (4, 6) };
        Assert.Equal(expected, LevelSpans(content, category, 1));
        Assert.Equal(expected, LevelSpans(content, category, 2));
    }

    [Theory]
    [InlineData("south")]
    [InlineData("iso")]
    public void Collect_JudgesACoverByItsDepthBesideTheEdgeNotByItsNearestCorner(string direction)
    {
        var frame = Panel(901, 1, 2, 1, 4, 0, 0, BuiltInCategory.OST_GenericModel, direction);
        // The cover starts 3 ft in front of the frame, but where the frame stands it is already 2 to 3 ft behind.
        var cover = Panel(902, -4, 3, 0, 5, -3, 4, direction: direction);

        var content = ElevationPrinter.Collect(Document(frame, cover), direction)!;

        Assert.Equal(4, content.Edges.Count(edge => edge.CategoryId == frame.CategoryId));
    }

    [Fact]
    public void Collect_ClipsALeaningEdgeWhereItPassesBehindAFlatFace()
    {
        const BuiltInCategory category = BuiltInCategory.OST_GenericModel;
        var leaning = Panel(901, 0, 6, 1, 2, -3, 3, category);
        var wall = Panel(902, -1, 7, 0, 3, 0, 0);

        var content = ElevationPrinter.Collect(Document(leaning, wall), "south")!;

        // It is cut where it passes through the wall, not where it is a millimetre behind it.
        var expected = new List<(double, double)> { (0, 3) };
        Assert.Equal(expected, LevelSpans(content, category, 1));
        Assert.Equal(expected, LevelSpans(content, category, 2));
        Assert.DoesNotContain(content.Edges, edge => edge.CategoryId == (int)category
            && Math.Abs(Math.Min(edge.X1, edge.X2) - 6 * FeetToMillimetres) < 1);
    }

    [Theory]
    [InlineData(BuiltInCategory.OST_StructuralFraming, 2)]
    // shortcut: other tessellated surfaces keep the midpoint rule until only their silhouettes are inked.
    [InlineData(BuiltInCategory.OST_GenericModel, 0)]
    public void Collect_ClipsTheEdgesOfATessellatedSurfaceByPiecesOnlyInStructuralFraming(
        BuiltInCategory category, int pieces)
    {
        var rear = Panel(901, 0, 10, 1, 2, 0, 0, category);
        var facet = rear.Geometry!.Faces[0];
        facet.PlaneSurface = false;
        facet.MeshMarker = 1;
        facet.GeometryNode = 11;
        var strip = Panel(902, 4, 6, 0, 3, -2, -2);

        var content = ElevationPrinter.Collect(Document(rear, strip), "south")!;

        Assert.Equal(pieces, LevelSpans(content, category, 1).Count);
    }

    [Fact]
    public void Collect_DoesNotBringBackBehindARailingWhatAWallAlsoCovers()
    {
        // The rail's lower side runs along the head of the window, which the railing pass inks again. A pier in front
        // of both hides the middle of that head, and the pass must leave that stretch hidden.
        const int windows = (int)BuiltInCategory.OST_Windows;
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        var window = QuadWall(901, [[8, 0, 1], [8, 6, 1], [8, 6, 3], [8, 0, 3]], [1, 0, 0], windows);
        var rail = QuadWall(902, [[9, -1, 3], [9, 7, 3], [9, 7, 3.5], [9, -1, 3.5]], [1, 0, 0],
            (int)BuiltInCategory.OST_StairsRailing);
        var pier = QuadWall(903, [[9.5, 2, 0], [9.5, 4, 0], [9.5, 4, 4], [9.5, 2, 4]], [1, 0, 0]);

        var content = ElevationPrinter.Collect(Document(view, window, rail, pier), "section", planeView: view)!;

        Assert.Equal(new List<(double, double)> { (0, 2), (4, 6) },
            LevelSpans(content, BuiltInCategory.OST_Windows, 3));
    }

    [Fact]
    public void AddPieces_KeepsAnEdgeNothingIsTakenFromHoweverShort()
    {
        var edge = new ElevationPrinter.CollectedEdge(0, 0, 0.08, 0, 0, 0, 0, -1, 0, 0, 0, 0);
        var pieces = new List<ElevationPrinter.CollectedEdge>();

        ElevationPrinter.AddPieces(pieces, edge, []);
        ElevationPrinter.AddPieces(pieces, edge, [(0, 1)]);

        Assert.Same(edge, Assert.Single(pieces));
    }

    [Fact]
    public void Collect_ANearlyEdgeOnFaceIsNeverNearerThanItsNearestCorner()
    {
        // The sliver is 0.9 mm wide on the sheet and 8 ft deep. Its plane, carried 0.3 mm past its side,
        // would stand 3.7 ft in front of the frame although every corner of the sliver is behind it.
        double width = 0.9 / FeetToMillimetres, beside = 1.2 / FeetToMillimetres;
        var sliver = Panel(901, 0, width, 0, 20, 7, -1);
        var frame = Panel(902, beside, 2, 5, 15, -1.5, -1.5, BuiltInCategory.OST_GenericModel);

        var content = ElevationPrinter.Collect(Document(sliver, frame), "south")!;

        var side = Assert.Single(content.Edges, edge => edge.CategoryId == frame.CategoryId
            && Math.Abs(edge.X1 - 1.2) < 0.01 && Math.Abs(edge.X2 - 1.2) < 0.01);
        Assert.Equal(10 * FeetToMillimetres, Math.Abs(side.Y2 - side.Y1), 3);
    }

    [Fact]
    public void Collect_KeepsTheDashOriginOfAViewLineCutByANearerWall()
    {
        const int styleId = 700;
        var view = SectionView(900, [10, 0, 0]);
        var window = QuadWall(600, [[9, 0, 0], [9, 4, 0], [9, 4, 3], [9, 0, 3]], [1, 0, 0],
            (int)BuiltInCategory.OST_Windows);
        window.Geometry!.ViewFacingLines = [new([9, 1, 1], [9, 3, 1], [-1, 0, 0], styleId, null)];
        var pier = QuadWall(601, [[9.5, 1.75, 0], [9.5, 2.25, 0], [9.5, 2.25, 2], [9.5, 1.75, 2]], [1, 0, 0]);
        var document = Document(view, window, pier);
        document.RawData.GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
        {
            [styleId] = (707, -1, 1, 1, 0, 711),
        };
        document.RawData.LinePatterns = new Dictionary<int, (string, List<(double, int)>)>
        {
            [711] = ("Dash", [(0.005, 0), (0.0025, 1)]),
        };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        var lines = content.Edges.Where(edge => edge.ViewLineStyleId == styleId).OrderBy(edge => edge.X1).ToArray();
        Assert.Equal(2, lines.Length);
        Assert.Equal(1.75 * FeetToMillimetres, lines[0].X2, 6);
        Assert.Equal(2.25 * FeetToMillimetres, lines[1].X1, 6);
        Assert.All(lines, line =>
        {
            Assert.Equal(FeetToMillimetres, Assert.IsType<ElevationPrinter.CollectedEdge>(line.UnclippedViewLine).X1, 6);
            Assert.Equal(3 * FeetToMillimetres, line.UnclippedViewLine!.X2, 6);
        });
    }

    private static Element ProjectLevel(int id, string name, double elevationFeet) => Level(id, name, elevationFeet, "Level");

    private static Element FamilyLevel(int id, string name, double elevationFeet) => Level(id, name, elevationFeet, null);

    private static Element Level(int id, string name, double elevationFeet, string? rootClassName)
    {
        var level = new Element
        {
            Id = id,
            CategoryId = (int)BuiltInCategory.OST_Levels,
            NativeRootClassName = rootClassName,
            Name = name,
        };
        Add(level, BuiltInParameter.LEVEL_ELEV, StorageType.Double, elevationFeet);
        return level;
    }

    [Fact]
    public void Collect_ShowsOnlyProjectLevels()
    {
        // The families each carry their own reference levels under the same category; an elevation notes
        // only the level records of the project, not the family ones.
        var document = Document(
            WallWithFace(600),
            ProjectLevel(700, "Level 1", 0),
            FamilyLevel(701, "Ref. Level", 0.5));

        var content = ElevationPrinter.Collect(document, "south")!;

        var level = Assert.Single(content.Levels);
        Assert.Equal("Level 1", level.Label);
    }

    private static ElevationPrinter.CollectedEdge H(double x1, double x2, double y, double depth) =>
        new(x1, y, x2, y, depth, depth, 0, -1, 0, 0, 1, 0);

    [Fact]
    public void Collect_FineSectionKeepsADoorEdgeWhenItsCoincidentWallEdgeIsHidden()
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        var rear = QuadWall(901, [[7, 0, 0], [7, 4, 0], [7, 4, 4], [7, 0, 4]], [1, 0, 0]);
        var cover = QuadWall(902, [[7.5, -1, -1], [7.5, 5, -1], [7.5, 5, 5], [7.5, -1, 5]], [1, 0, 0]);
        int doorCategory = (int)BuiltInCategory.OST_Doors;
        var door = QuadWall(903, [[8, 0, 0], [8, 4, 0], [8, 4, 4], [8, 0, 4]], [1, 0, 0], doorCategory);
        var document = Document(view, rear, cover, door);

        var content = ElevationPrinter.Collect(document, "section", planeView: view, viewportScale: 20)!;

        Assert.Contains(content.Edges, edge => edge.CategoryId == doorCategory
            && edge.X1 == 0 && edge.X2 == 0 && Math.Abs(edge.Y1 - edge.Y2) > 1000);
    }

    [Fact]
    public void DrawContent_InksAnExactlyOverlappingClippedDoorSpanOnce()
    {
        var doorCategory = (int)BuiltInCategory.OST_Doors;
        var edge = new ElevationPrinter.CollectedEdge(50, 20, 50, 200, 100, 100, 0, -1, 0, 0, 0, 0,
            CategoryId: doorCategory);
        var farther = edge with { Y2 = 150, MidDepth = 200, Depth = 200 };
        var content = new ElevationPrinter.ElevationContent([], [], [], [], [edge, farther], 0, 0, 100, 200,
            KeepDoorDepths: true);
        var page = new PdfDocument().AddPage(PdfPageSize.A1.Landscape);

        ElevationPrinter.DrawContent(page, content, 20, 0, 0, 0.82, clipRect: (0, 0, 100, 100));

        Assert.Equal(1, CountOccurrences(page.Content, " l S\n"));
    }

    [Theory]
    [InlineData(true, false, 0.0, false, true)]
    [InlineData(true, false, 0.0, true, false)]
    [InlineData(true, false, 0.8, false, false)]
    [InlineData(true, true, 0.0, false, false)]
    [InlineData(false, false, 0.0, false, false)]
    public void Collect_UsesTheAuthoredOpaqueDoorFinishInAnAmbientFineSection(
        bool showAmbientShadows, bool useRenderAppearance, double transparency, bool glazedDoor, bool expected)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -1, -1, 5, 5, true);
        var finish = new Element
        {
            Id = 901, HasShadingAppearance = true, SerializedMaterialUsesRenderAppearance = useRenderAppearance,
            SerializedMaterialTransparency = transparency,
        };
        Add(finish, BuiltInParameter.MATERIAL_PARAM_COLOR, StorageType.Integer, 0xb4b4b4);
        var door = QuadWall(902, [[8, 0, 0], [8, 4, 0], [8, 4, 4], [8, 0, 4]], [1, 0, 0],
            (int)BuiltInCategory.OST_Doors);
        var panel = Assert.Single(door.Geometry!.Faces);
        panel.PlaneSurface = true;
        panel.NestedRenderStyleId = finish.Id;
        var glass = new Element { Id = 903, HasShadingAppearance = true, SerializedMaterialTransparency = 0.9 };
        if (glazedDoor)
        {
            var pane = Assert.Single(QuadWall(904, [[8, 1, 1], [8, 2, 1], [8, 2, 3], [8, 1, 3]],
                [1, 0, 0]).Geometry!.Faces);
            pane.PlaneSurface = true;
            pane.NestedRenderStyleId = glass.Id;
            door.Geometry!.Faces.Add(pane);
        }
        var document = Document(view, finish, door, glass);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        if (showAmbientShadows) document.RawData.ViewAmbientFractions = new Dictionary<int, double> { [view.Id] = 0.5 };

        var section = ElevationPrinter.Collect(document, "section", planeView: view, viewportScale: 20)!;

        if (expected)
            Assert.Equal(180 / 255d, Assert.Single(section.FaceFills!).Value!.Value, 10);
        else
            Assert.Null(section.FaceFills);
    }

    [Theory]
    [InlineData(true, true, false, 0, 5, true)]
    [InlineData(true, true, false, 0, 4, true)]
    [InlineData(true, true, false, 0, 1, false)]
    [InlineData(false, true, false, 0, 5, false)]
    [InlineData(true, false, false, 0, 5, false)]
    [InlineData(true, true, null, 0, 5, false)]
    [InlineData(true, true, true, 0, 5, false)]
    [InlineData(true, true, false, 0.5, 5, false)]
    public void Collect_ShadesTheSavedWallFaceFinishInAnAmbientFineSection(
        bool callout, bool ambientShadows, bool? useRenderAppearance, double transparency, int layerFunction, bool expected)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -1, -1, 5, 5, true);
        view.SectionViewerId = 903;
        var finish = new Element
        {
            Id = 901, HasShadingAppearance = true, SerializedMaterialUsesRenderAppearance = useRenderAppearance,
            SerializedMaterialTransparency = transparency,
        };
        Add(finish, BuiltInParameter.MATERIAL_PARAM_COLOR, StorageType.Integer, 0xdbdbdb);
        var wall = QuadWall(902, [[8, 0, 0], [8, 4, 0], [8, 4, 4], [8, 0, 4]], [1, 0, 0]);
        var face = Assert.Single(wall.Geometry!.Faces);
        face.PlaneSurface = true;
        face.RenderStyleId = finish.Id;
        var wallType = new Element
        {
            Id = 905,
            SerializedHostTypeLayers = [new(BitConverter.DoubleToInt64Bits(0.05), layerFunction, 0, finish.Id, -1, 0, 0)],
        };
        wall.TypeId = wallType.Id;
        var document = Document(view, wall, finish, wallType);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        if (callout)
            document.RawData.SectionViews = new Dictionary<int, (int, double, IReadOnlyList<double[]>?)>
            {
                [903] = (904, 50, null),
            };
        if (ambientShadows) document.RawData.ViewAmbientFractions = new Dictionary<int, double> { [view.Id] = 0.5 };

        var section = ElevationPrinter.Collect(document, "section", planeView: view, viewportScale: 20)!;

        if (expected)
            Assert.Equal(219 / 255d, Assert.Single(section.FaceFills!).Value!.Value, 10);
        else
            Assert.Null(section.FaceFills);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void Collect_UsesNeutralFillOnAnAlignedSlabSideInAnAmbientCallout(bool callout, bool ambientShadows)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        view.ViewCrop = new ViewCropFrame(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -5, -5, 5, 5, true);
        if (callout) view.SectionViewerId = 903;
        var slab = QuadWall(901, [[8, 0, 0], [8, 2, 0], [8, 2, 1], [8, 0, 1]], [1, 0, 0],
            (int)BuiltInCategory.OST_Floors);
        var blocker = QuadWall(902, [[9, -5, -5], [9, 5, -5], [9, 5, 5], [9, -5, 5]], [1, 0, 0]);
        slab.Geometry!.Faces[0].PlaneSurface = true;
        blocker.Geometry!.Faces[0].PlaneSurface = true;
        var document = Document(view, slab, blocker);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        document.RawData.SectionViews = new Dictionary<int, (int, double, IReadOnlyList<double[]>?)>
        {
            [903] = (904, 50, null),
        };
        if (ambientShadows) document.RawData.ViewAmbientFractions = new Dictionary<int, double> { [view.Id] = 0.5 };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        var side = Assert.Single(content.Faces, face => Math.Abs(face.Depth + 8 * FeetToMillimetres) < 1e-6);
        double? expected = callout && ambientShadows ? 253 / 255d : null;
        Assert.Equal(expected, content.FaceFills?.GetValueOrDefault(side.Points));
        Assert.Equal(!callout && ambientShadows, content.AmbientTones?.ContainsKey(side.Points) == true);
    }

    [Theory]
    [InlineData(BuiltInCategory.OST_Floors, true, false, false, true, false)]
    [InlineData(BuiltInCategory.OST_Floors, true, false, false, false, true)]
    [InlineData(BuiltInCategory.OST_Floors, true, false, true, true, true)]
    [InlineData(BuiltInCategory.OST_Floors, false, false, false, true, true)]
    [InlineData(BuiltInCategory.OST_StairsRailing, true, false, false, true, false)]
    [InlineData(BuiltInCategory.OST_StairsRailingBaluster, true, false, false, true, false)]
    [InlineData(BuiltInCategory.OST_StairsRailingBaluster, true, false, false, false, true)]
    [InlineData(BuiltInCategory.OST_StairsRailingBaluster, true, false, true, true, true)]
    [InlineData(BuiltInCategory.OST_StairsRailingBaluster, false, false, false, true, true)]
    [InlineData(BuiltInCategory.OST_CurtainWallMullions, true, false, false, true, false)]
    [InlineData(BuiltInCategory.OST_CurtainWallMullions, true, false, false, false, true)]
    [InlineData(BuiltInCategory.OST_CurtainWallMullions, true, false, true, true, true)]
    [InlineData(BuiltInCategory.OST_CurtainWallMullions, false, false, false, true, true)]
    [InlineData(BuiltInCategory.OST_StairsRailing, true, true, false, true, false)]
    [InlineData(BuiltInCategory.OST_CurtainWallMullions, true, true, false, true, false)]
    [InlineData(BuiltInCategory.OST_CurtainWallMullions, true, true, false, false, true)]
    [InlineData(BuiltInCategory.OST_CurtainWallMullions, true, true, true, true, true)]
    public void Collect_ShadesProjectedDetailSidesWithVisibleBlockers(
        BuiltInCategory category, bool detailView, bool fullSection, bool crossesCut, bool edgeOn, bool shaded)
    {
        var view = SectionView(900, [0, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 10);
        view.SectionViewerId = 903;
        view.ViewCrop = new ViewCropFrame(0, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -5, -5, 5, 5, true);
        var receiver = QuadWall(901, [[-4, 0, 0], [-4, 4, 0], [-4, 4, 1], [-4, 0, 1]], [1, 0, 0],
            (int)category);
        Assert.Single(receiver.Geometry!.Faces).PlaneSurface = true;
        if (crossesCut)
            receiver.Geometry.Faces.Add(new GeoFace
            {
                OuterVertices = [[-4, 0, 1], [1, 0, 1], [1, 4, 1], [-4, 4, 1]],
                Normal = [0, 0, 1], PlaneSurface = true,
            });
        var blocker = edgeOn
            ? QuadWall(902, [[-5, -0.1, -5], [0, -0.1, -5], [0, -0.1, 5], [-5, -0.1, 5]], [0, 1, 0])
            : QuadWall(902, [[-2, -5, -5], [-2, 5, -5], [-2, 5, 5], [-2, -5, 5]], [1, 0, 0]);
        Assert.Single(blocker.Geometry!.Faces).PlaneSurface = true;
        var document = Document(view, receiver, blocker);
        if (detailView) document.RawData.DetailSectionViews = new HashSet<int> { view.Id };
        document.RawData.SectionViews = new Dictionary<int, (int, double, IReadOnlyList<double[]>?)>
            { [903] = (904, 20, null) };
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        document.RawData.ViewAmbientFractions = new Dictionary<int, double> { [view.Id] = 0.5 };

        var content = Assert.IsType<ElevationPrinter.ElevationContent>(ElevationPrinter.Collect(document, "section",
            planeView: view, isDetail: !fullSection,
            cropWindow: fullSection ? null : SheetComposer.CropContentRect(view.ViewCrop!)));

        var side = Assert.Single(content.Faces, face => Math.Abs(face.Depth - 4 * FeetToMillimetres) < 1e-6).Points;
        Assert.Equal(detailView && !crossesCut ? 253 / 255d : (double?)null, content.FaceFills?.GetValueOrDefault(side));
        Assert.Equal(shaded, content.AmbientTones?.ContainsKey(side) == true);
    }

    [Theory]
    [InlineData(true, false, -8d, true)]
    [InlineData(true, true, -8d, false)]
    [InlineData(true, false, 2d, false)]
    [InlineData(false, false, -8d, false)]
    [InlineData(true, false, null, true)]
    public void Collect_LightsProjectedTopRailFacesUpToTheCalloutPlane(
        bool callout, bool hiddenWall, double? wallX, bool shaded)
    {
        var view = SectionView(900, [0, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        view.SectionViewerId = 903;
        view.ViewCrop = new(0, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -20, -20, 20, 20, true);
        var rail = QuadWall(901, [[-18, 0, 0], [-18, 2, 0], [-18, 2, 1], [-18, 0, 1]], [1, 0, 0],
            (int)BuiltInCategory.OST_RailingTopRail);
        var wall = wallX is double x
            ? QuadWall(902, [[x, -18, -18], [x, 18, -18], [x, 18, 18], [x, -18, 18]], [1, 0, 0])
            : QuadWall(902, [[-17, 2.2, -18], [-1, 2.2, -18], [-1, 2.2, 18], [-17, 2.2, 18]], [0, 1, 0]);
        Assert.Single(rail.Geometry!.Faces).PlaneSurface = true;
        Assert.Single(wall.Geometry!.Faces).PlaneSurface = true;
        // Keep the rail fully projected in the edge-on wall case.
        if (wallX.HasValue)
            rail.Geometry.Faces.Add(new GeoFace
            {
                OuterVertices = [[1, 0, 0], [1, 2, 0], [1, 2, 1], [1, 0, 1]],
                Normal = [1, 0, 0], PlaneSurface = true,
            });
        var document = Document(view, rail, wall);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        document.RawData.ViewAmbientFractions = new Dictionary<int, double> { [view.Id] = 0.5 };
        if (callout) document.RawData.SectionViews = new Dictionary<int, (int, double, IReadOnlyList<double[]>?)>
            { [903] = (904, 20, null) };
        if (hiddenWall) document.RawData.ViewHiddenElements = new Dictionary<int, HashSet<int>> { [view.Id] = [wall.Id] };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;
        var side = Assert.Single(content.Faces, face => Math.Abs(face.Depth - 18 * FeetToMillimetres) < 1e-6).Points;
        Assert.Equal(callout ? 253 / 255d : (double?)null, content.FaceFills?.GetValueOrDefault(side));
        Assert.Equal(shaded, content.AmbientTones?.ContainsKey(side) == true);
        if (shaded)
            Assert.Contains(content.AmbientTones![side].Image.Rgb, value => value < 253);
    }

    [Theory]
    [InlineData(true, true, false, false)]
    [InlineData(true, true, true, true)]
    [InlineData(true, false, false, true)]
    [InlineData(false, true, false, true)]
    public void Collect_UsesTheExpandedRailingInAFullSectionCallout(
        bool callout, bool placed, bool clipped, bool drawsSymbol)
    {
        var view = SectionView(900, [0, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        view.SectionViewerId = 904;
        view.ViewCrop = new ViewCropFrame(0, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -5, -5, 5, 5, true);
        var rail = QuadWall(901, [[-3, 0, 0], [-3, 2, 0], [-3, 2, 1], [-3, 0, 1]], [1, 0, 0],
            (int)BuiltInCategory.OST_StairsRailing);
        var symbol = QuadWall(902, [[-2, 0, 0], [-2, 2, 0], [-2, 2, 1], [-2, 0, 1]], [1, 0, 0],
            (int)BuiltInCategory.OST_IOSModelGroups);
        symbol.NativeRecordClass = 492;
        symbol.SerializedOwningElementId = rail.Id;
        rail.SerializedBaseRailingSymbolId = symbol.Id;
        rail.Geometry!.Faces.Add(new GeoFace
        {
            OuterVertices = [[-4, 0, 2], [-4, 2, 2], [-4, 2, 3], [-4, 0, 3]], Normal = [1, 0, 0],
        });
        rail.Geometry.PlacedSymbolClipped = clipped;
        var additionalRail = new GeoInstance { SymbolId = 903, Transform = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0] };
        var placedRail = new GeoInstance { SymbolId = symbol.Id, Transform = [1, 0, 0, 0, 1, 0, 0, 0, 1, -1, 0, 0] };
        rail.Geometry.Instances = placed ? [additionalRail, placedRail] : [additionalRail];

        var document = Document(view, rail, symbol);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        if (callout) document.RawData.SectionViews = new Dictionary<int, (int, double, IReadOnlyList<double[]>?)>
            { [904] = (905, 20, null) };
        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        Assert.Contains(content.Faces, face => Math.Abs(face.Depth - 3 * FeetToMillimetres) < 1e-6);
        Assert.Equal(drawsSymbol, content.Faces.Any(face => Math.Abs(face.Depth - 2 * FeetToMillimetres) < 1e-6));
    }

    [Theory]
    [InlineData(true, true, 0, true)]
    [InlineData(false, true, 0, false)]
    [InlineData(true, false, 0, false)]
    [InlineData(true, true, 0.5, false)]
    public void Collect_ShadesFurnitureFacetsWithASavedCylinderInAFineCallout(
        bool cylinder, bool callout, double transparency, bool shaded)
    {
        var view = SectionView(900, [0, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        view.ViewCrop = new ViewCropFrame(0, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -5, -5, 5, 5, true);
        if (callout) view.SectionViewerId = 903;
        var furniture = QuadWall(901, [[-3, 0, 0], [-3.5, 0.5, 0], [-3.5, 0.5, 2], [-3, 0, 2]],
            [Math.Sqrt(0.5), Math.Sqrt(0.5), 0], (int)BuiltInCategory.OST_Furniture);
        furniture.NativeRootClassName = "FamilyInstance";
        furniture.NativeRootClassChain = ["FamilyInstance"];
        var material = new Element { Id = 905, SerializedMaterialTransparency = transparency };
        var facet = Assert.Single(furniture.Geometry!.Faces);
        facet.RenderStyleId = material.Id;
        facet.GeometryNode = 1;
        facet.MeshMarker = 2;
        if (cylinder)
            furniture.Geometry.MeshNodes =
            [
                new GeometryNode(1, 0, [new BrFace
                {
                    Marker = 2, SurfaceKind = SurfaceKind.Cylinder, Loops = [],
                    Cylinder = new CylinderSurface
                    {
                        Radius = 0.5, Origin = [-3.5, 0, 0], Axis = [0, 0, 1], Ref = [1, 0, 0],
                        UScale = 0.5, AngleLo = 0, AngleHi = Math.PI / 2, HeightLo = 0, HeightHi = 2,
                    },
                }], 1),
            ];
        var blocker = QuadWall(902, [[-1, -5, -5], [-1, 5, -5], [-1, 5, 5], [-1, -5, 5]], [1, 0, 0]);
        Assert.Single(blocker.Geometry!.Faces).PlaneSurface = true;
        var document = Document(view, furniture, blocker, material);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        document.RawData.SectionViews = new Dictionary<int, (int, double, IReadOnlyList<double[]>?)>
            { [903] = (904, 50, null) };
        document.RawData.ViewAmbientFractions = new Dictionary<int, double> { [view.Id] = 0.5 };

        var section = Assert.IsType<ElevationPrinter.ElevationContent>(
            ElevationPrinter.Collect(document, "section", planeView: view));

        var surface = Assert.Single(section.Faces, face => Math.Abs(face.Depth - 3.25 * FeetToMillimetres) < 1e-6);
        var tone = section.AmbientTones?.GetValueOrDefault(surface.Points);
        Assert.Equal(shaded, tone != null);
        if (tone != null) Assert.Contains(tone.Image.Rgb, channel => channel < 250);
    }

    [Theory]
    [InlineData(20, 14, true, true, false, 0, true)]
    [InlineData(20, 22, true, true, false, 0, false)]
    [InlineData(10, 14, true, true, false, 0, false)]
    [InlineData(20, 14, true, false, false, 0, false)]
    [InlineData(20, 14, false, true, false, 0, false)]
    [InlineData(20, 14, true, true, true, 0, false)]
    [InlineData(20, 14, true, true, false, 0.5, false)]
    public void Collect_ShadesAWhiteProjectedStructuralSlabSideThroughTheSection(
        double cutX, double blockerX, bool ambientShadows, bool structural, bool useRenderAppearance,
        double transparency, bool expected)
    {
        var view = SectionView(900, [cutX, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        view.ViewCrop = new ViewCropFrame(cutX, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -1, -1, 5, 5, true);
        var material = new Element
        {
            Id = 901, HasShadingAppearance = true, SerializedMaterialUsesRenderAppearance = useRenderAppearance,
            SerializedMaterialTransparency = transparency,
        };
        Add(material, BuiltInParameter.MATERIAL_PARAM_COLOR, StorageType.Integer, 0xc0c0c0);
        var slab = QuadWall(902, [[8, 0, 0], [8, 4, 0], [8, 4, 1], [8, 0, 1]], [1, 0, 0],
            (int)BuiltInCategory.OST_Floors);
        Assert.Single(slab.Geometry!.Faces).PlaneSurface = true;
        var top = Assert.Single(QuadWall(903, [[6, 0, 1], [8, 0, 1], [8, 4, 1], [6, 4, 1]], [0, 0, 1]).Geometry!.Faces);
        top.PlaneSurface = true;
        slab.Geometry.Faces.Add(top);
        Add(slab, BuiltInParameter.FLOOR_PARAM_IS_STRUCTURAL, StorageType.Integer, structural ? 1 : 0);
        Add(slab, BuiltInParameter.STRUCTURAL_MATERIAL_PARAM, StorageType.ElementId, material.Id);
        var blocker = QuadWall(904, [[blockerX, -10, -10], [blockerX, 10, -10],
            [blockerX, 10, 10], [blockerX, -10, 10]], [1, 0, 0]);
        Assert.Single(blocker.Geometry!.Faces).PlaneSurface = true;
        var document = Document(view, slab, material, blocker);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        if (ambientShadows) document.RawData.ViewAmbientFractions = new Dictionary<int, double> { [view.Id] = 0.5 };

        var section = ElevationPrinter.Collect(document, "section", planeView: view, viewportScale: 20)!;

        Assert.Null(section.FaceFills);
        var side = Assert.Single(section.Faces, face => Math.Abs(face.Depth + 8 * FeetToMillimetres) < 1e-6);
        var tone = section.AmbientTones?.GetValueOrDefault(side.Points);
        Assert.Equal(expected, tone != null);
        if (tone != null) Assert.All(tone.Image.Rgb, sample => Assert.InRange(sample, (byte)188, (byte)254));
    }

    [Theory]
    [InlineData(0, false, true, false, false)]
    [InlineData(1, false, true, true, false)]
    [InlineData(null, false, true, true, false)]
    [InlineData(0, null, true, true, false)]
    [InlineData(0, false, false, true, false)]
    [InlineData(0, true, true, false, false)]
    [InlineData(0, true, false, true, false)]
    [InlineData(1, true, true, true, false)]
    [InlineData(0, false, true, false, true)]
    [InlineData(0, true, true, false, true)]
    [InlineData(0, null, true, true, true)]
    [InlineData(0, false, false, true, true)]
    public void Collect_UsesProjectedAmbientOccludersForTheFinishesOfAnUnattachedExteriorWall(
        int? topAttached, bool? exteriorFace, bool edgeOn, bool castsShadow, bool detail)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 50);
        view.ViewCrop = new(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -1, -1, 5, 5, true);
        var wall = QuadWall(902, [[8, 0, 0], [8, 2, 0], [8, 2, 2], [8, 0, 2]], [1, 0, 0]);
        var finish = Assert.Single(wall.Geometry!.Faces);
        finish.PlaneSurface = true;
        finish.RenderStyleId = exteriorFace switch { true => 907, false => 901, null => 906 };
        var wallType = new Element
        {
            Id = 905,
            SerializedBasicWallTypeFunction = 1,
            SerializedHostTypeLayers =
            [
                new(BitConverter.DoubleToInt64Bits(0.05), 5, 0, 907, -1, 0, 0),
                new(BitConverter.DoubleToInt64Bits(0.3), 1, 0, 906, -1, 0, 0),
                new(BitConverter.DoubleToInt64Bits(0.05), 4, 0, 901, -1, 0, 0),
            ],
        };
        wall.TypeId = wallType.Id;
        if (topAttached.HasValue)
            Add(wall, BuiltInParameter.WALL_TOP_IS_ATTACHED, StorageType.Integer, topAttached.Value);
        var blocker = edgeOn
            ? QuadWall(903, [[8.05, -0.25, -2], [9.9, -0.25, -2], [9.9, -0.25, 4], [8.05, -0.25, 4]], [0, 1, 0])
            : QuadWall(903, [[9, -2, -2], [9, 4, -2], [9, 4, 4], [9, -2, 4]], [-1, 0, 0]);
        Assert.Single(blocker.Geometry!.Faces).PlaneSurface = true;
        var document = Document(view, wallType, wall, blocker);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        document.RawData.ViewAmbientFractions = new Dictionary<int, double> { [view.Id] = 0.5 };

        var content = ElevationPrinter.Collect(document, "section", planeView: view, isDetail: detail,
            cropWindow: detail ? SheetComposer.CropContentRect(view.ViewCrop!) : null)!;
        var receiver = Assert.Single(content.Faces, face => Math.Abs(face.Depth + 8 * FeetToMillimetres) < 1e-6);

        Assert.Equal(castsShadow, content.AmbientTones?.ContainsKey(receiver.Points) == true);
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    public void Collect_UsesTheNeutralBaseOnProjectedUprightMullionsInFineSections(
        bool upright, bool crossesCut, bool neutral)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 50);
        view.ViewCrop = new(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -3, -3, 5, 5, true);
        double width = upright ? 1 : 2, height = upright ? 2 : 1;
        var mullion = QuadWall(901, [[8, 0, 0], [8, width, 0], [8, width, height], [8, 0, height]], [1, 0, 0],
            (int)BuiltInCategory.OST_CurtainWallMullions);
        mullion.Transform = new InstanceTransform { BasisZ = upright ? [0, 0, 1] : [0, 1, 0] };
        Assert.Single(mullion.Geometry!.Faces).PlaneSurface = true;
        if (crossesCut)
        {
            var crossing = QuadWall(902, [[9, 20, 0], [11, 20, 0], [11, 20, 2], [9, 20, 2]], [0, -1, 0]);
            var face = Assert.Single(crossing.Geometry!.Faces);
            face.PlaneSurface = true;
            mullion.Geometry.Faces.Add(face);
        }
        var blocker = QuadWall(903, [[8.05, -0.25, -2], [9.9, -0.25, -2], [9.9, -0.25, 4], [8.05, -0.25, 4]], [0, 1, 0],
            (int)BuiltInCategory.OST_Floors);
        Assert.Single(blocker.Geometry!.Faces).PlaneSurface = true;
        var document = Document(view, mullion, blocker);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        document.RawData.ViewAmbientFractions = new Dictionary<int, double> { [view.Id] = 0.5 };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;
        var receiver = Assert.Single(content.Faces, face => Math.Abs(face.Depth + 8 * FeetToMillimetres) < 1e-6);
        Assert.Equal(neutral ? 253 / 255d : (double?)null, content.FaceFills?.GetValueOrDefault(receiver.Points));
        Assert.Equal(!neutral, content.AmbientTones?.ContainsKey(receiver.Points) == true);
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    public void Collect_OrientsDirectLightOnProjectedRisersInOpaqueDetails(
        bool detail, bool stairCrossesCut, bool shadesRiser)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        view.ViewCrop = new(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -3, -3, 5, 5, true);
        var stair = QuadWall(901, [[8, 0, 0], [7.25, 1, 0], [7.25, 1, 2], [8, 0, 2]], [0.8, 0.6, 0],
            (int)BuiltInCategory.OST_Stairs);
        Assert.Single(stair.Geometry!.Faces).PlaneSurface = true;
        if (stairCrossesCut)
        {
            var crossing = QuadWall(902, [[9, 20, 0], [11, 20, 0], [11, 20, 2], [9, 20, 2]], [0, -1, 0]);
            var face = Assert.Single(crossing.Geometry!.Faces);
            face.PlaneSurface = true;
            stair.Geometry.Faces.Add(face);
        }
        var document = Document(view, stair);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        document.RawData.ViewAmbientFractions = new Dictionary<int, double> { [view.Id] = 0.5 };

        var content = ElevationPrinter.Collect(document, "section", planeView: view, isDetail: detail,
            cropWindow: detail ? SheetComposer.CropContentRect(view.ViewCrop!) : null)!;

        var riser = Assert.Single(content.Faces, face => face.Points.Min(p => p.X) == 0);
        var tone = content.AmbientTones?.GetValueOrDefault(riser.Points);
        Assert.Equal(shadesRiser, tone != null);
        if (tone != null) Assert.All(tone.Image.Rgb, value => Assert.Equal((byte)243, value));
    }

    [Theory]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    public void AmbientOcclusion_ScreensHiddenCastersOnProjectedWallEnds(bool visibleOnly, bool covered, bool shaded)
    {
        var ambient = new ElevationPrinter.AmbientOcclusion(0.5, (0, 0, 100, 100));
        List<(double X, double Y)> wall = [(0, 0), (100, 0), (100, 100), (0, 100)];
        ambient.AddReceiver(wall, null, new(0, 0, 3000), -System.Numerics.Vector3.UnitZ,
            ignoreEdgeOnHits: true, visibleProjectedCastersOnly: visibleOnly);
        AddUpright(2920);
        if (covered) AddUpright(100);

        Assert.Equal(shaded, ambient.Calculate(cutDepth: 0)?.ContainsKey(wall) == true);

        void AddUpright(float depth) => ambient.AddOccluder(
            [new(-120, -300, depth), new(-20, -300, depth), new(-20, 400, depth), new(-120, 400, depth)],
            -System.Numerics.Vector3.UnitZ);
    }

    [Theory]
    [InlineData(true, false, true, false, true, false)]
    [InlineData(true, false, true, false, false, true)]
    [InlineData(true, false, false, false, true, true)]
    [InlineData(true, false, true, true, true, true)]
    [InlineData(false, false, true, false, true, false)]
    [InlineData(false, false, true, false, false, true)]
    [InlineData(true, true, true, false, true, false)]
    [InlineData(true, true, true, false, false, true)]
    [InlineData(true, true, true, true, true, true)]
    public void Collect_UsesVisibleAmbientBlockersForTheUnfinishedEndOfASectionWall(
        bool callout, bool savedDetail, bool end, bool hasLayerMaterial, bool edgeOn, bool castsShadow)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        view.SectionViewerId = 904;
        view.ViewCrop = new(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -3, -3, 5, 5, true);
        var wall = QuadWall(901, [[8, 0, 0], [8, 2, 0], [8, 2, 2], [8, 0, 2]], [1, 0, 0]);
        wall.Location = new LocationCurve { CurveType = "Line", Direction = end ? [1, 0, 0] : [0, 1, 0] };
        var face = Assert.Single(wall.Geometry!.Faces);
        face.PlaneSurface = true;
        face.RenderStyleId = hasLayerMaterial ? 906 : 907;
        var wallType = new Element
        {
            Id = 905,
            SerializedHostTypeLayers =
            [
                new(BitConverter.DoubleToInt64Bits(0.25), 1, 0, 906, -1, 0, 0),
                new(BitConverter.DoubleToInt64Bits(0.1), 4, 0, 908, -1, 0, 0),
            ],
        };
        wall.TypeId = wallType.Id;
        var blocker = edgeOn
            ? QuadWall(902, [[8.05, -0.25, -2], [9.9, -0.25, -2], [9.9, -0.25, 4], [8.05, -0.25, 4]], [0, 1, 0],
                (int)BuiltInCategory.OST_Floors)
            : QuadWall(902, [[9, -2, -2], [9, 4, -2], [9, 4, 4], [9, -2, 4]], [-1, 0, 0]);
        Assert.Single(blocker.Geometry!.Faces).PlaneSurface = true;
        var document = Document(view, wallType, wall, blocker);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        document.RawData.ViewAmbientFractions = new Dictionary<int, double> { [view.Id] = 0.5 };
        if (callout) document.RawData.SectionViews = new Dictionary<int, (int, double, IReadOnlyList<double[]>?)>
            { [904] = (909, 20, null) };

        if (savedDetail) document.RawData.DetailSectionViews = new HashSet<int> { view.Id };

        var content = ElevationPrinter.Collect(document, "section", planeView: view, isDetail: savedDetail,
            cropWindow: savedDetail ? SheetComposer.CropContentRect(view.ViewCrop!) : null)!;
        var receiver = Assert.Single(content.Faces, projected => Math.Abs(projected.Depth + 8 * FeetToMillimetres) < 1e-6);

        Assert.Equal(end && !hasLayerMaterial ? 253 / 255d : (double?)null,
            content.FaceFills?.GetValueOrDefault(receiver.Points));
        Assert.Equal(castsShadow, content.AmbientTones?.ContainsKey(receiver.Points) == true);
    }

    [Theory]
    [InlineData(true, true, true, true)]
    [InlineData(true, true, false, false)]
    [InlineData(true, false, true, false)]
    [InlineData(false, true, true, false)]
    public void Collect_SamplesTerrainAtTheInwardFinishOfAFullSectionCallout(
        bool callout, bool inwardFinish, bool hasTerrain, bool shaded)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        view.SectionViewerId = 908;
        view.ViewCrop = new(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -3, -1, 3, 3, true);
        var wall = QuadWall(901, [[0, -2, 0], [0, 2, 0], [0, 2, 1], [0, -2, 1]], [1, 0, 0]);
        var face = Assert.Single(wall.Geometry!.Faces);
        face.PlaneSurface = true;
        face.RenderStyleId = inwardFinish ? 905 : 903;
        var wallType = new Element
        {
            Id = 902, SerializedBasicWallTypeFunction = 1,
            SerializedHostTypeLayers =
            [
                new(BitConverter.DoubleToInt64Bits(0.05), 5, 0, 903, -1, 0, 0),
                new(BitConverter.DoubleToInt64Bits(0.3), 1, 0, 904, -1, 0, 0),
                new(BitConverter.DoubleToInt64Bits(0.05), 4, 0, 905, -1, 0, 0),
            ],
        };
        wall.TypeId = wallType.Id;
        var terrain = QuadWall(906, [[6, -40, 2], [9, -40, 2], [9, 40, 2], [6, 40, 2]], [0, 0, 1],
            (int)BuiltInCategory.OST_Topography);
        Assert.Single(terrain.Geometry!.Faces).PlaneSurface = true;
        var document = hasTerrain ? Document(view, wallType, wall, terrain) : Document(view, wallType, wall);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        document.RawData.OpaqueViewsWithSurfacePatterns = new HashSet<int> { view.Id };
        document.RawData.ViewAmbientFractions = new Dictionary<int, double> { [view.Id] = 0.5 };
        document.RawData.ViewAmbientLight = new Dictionary<int, double> { [view.Id] = 0.5 };
        if (callout)
            document.RawData.SectionViews = new Dictionary<int, (int, double, IReadOnlyList<double[]>?)>
                { [908] = (909, 20, null) };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;
        var receiver = Assert.Single(content.Faces, projected => Math.Abs(projected.Depth) < 1e-6);

        Assert.Equal(shaded, content.AmbientTones?.ContainsKey(receiver.Points) == true);
    }

    [Theory]
    [InlineData(BuiltInCategory.OST_BuildingPad, false)]
    [InlineData(BuiltInCategory.OST_Floors, true)]
    public void Collect_KeepsPadsFromCastingAmbientShadowsInFineSections(
        BuiltInCategory category, bool castsShadow)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 50);
        view.ViewCrop = new(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -3, -3, 5, 5, true);
        var wall = QuadWall(901, [[8, 0, 0], [8, 2, 0], [8, 2, 2], [8, 0, 2]], [1, 0, 0]);
        Assert.Single(wall.Geometry!.Faces).PlaneSurface = true;
        var blocker = QuadWall(902, [[9, -2, -2], [9, 4, -2], [9, 4, 4], [9, -2, 4]], [-1, 0, 0],
            (int)category);
        Assert.Single(blocker.Geometry!.Faces).PlaneSurface = true;
        var document = Document(view, wall, blocker);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        document.RawData.ViewAmbientFractions = new Dictionary<int, double> { [view.Id] = 0.5 };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;
        var receiver = Assert.Single(content.Faces, face => Math.Abs(face.Depth + 8 * FeetToMillimetres) < 1e-6);
        Assert.Contains(content.Faces, face => Math.Abs(face.Depth + 9 * FeetToMillimetres) < 1e-6);
        Assert.Equal(castsShadow, content.AmbientTones?.ContainsKey(receiver.Points) == true);
    }

    [Theory]
    [InlineData(true, true, 1, true, true)]
    [InlineData(false, true, 1, true, false)]
    [InlineData(true, false, 1, true, false)]
    [InlineData(true, true, 1, false, false)]
    public void Collect_ShadesAProjectedSingleLayerExteriorStructuralWallAcrossItsBaseLevel(
        bool structural, bool matchesFace, int wallFunction, bool terrainVisible, bool shaded)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 50);
        view.ViewCrop = new(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -1, -1, 5, 5, true);
        var material = new Element { Id = 901, HasShadingAppearance = true, SerializedMaterialTransparency = 0 };
        var type = new Element
        {
            Id = 902, SerializedBasicWallTypeFunction = wallFunction,
            SerializedHostTypeLayers = [new(BitConverter.DoubleToInt64Bits(0.4), 1, -1, material.Id, -1, 0, 1)],
        };
        var wall = QuadWall(903, [[0, 0, 0], [0, 4, 0], [0, 4, 1], [0, 0, 1]], [1, 0, 0]);
        wall.TypeId = type.Id;
        var face = Assert.Single(wall.Geometry!.Faces);
        face.PlaneSurface = true;
        face.RenderStyleId = matchesFace ? material.Id : null;
        Add(wall, BuiltInParameter.WALL_STRUCTURAL_SIGNIFICANT, StorageType.Integer, structural ? 1 : 0);
        Add(wall, BuiltInParameter.STRUCTURAL_MATERIAL_PARAM, StorageType.ElementId, material.Id);
        var baseLevel = new Element { Id = 904, CategoryId = (int)BuiltInCategory.OST_Levels };
        Add(baseLevel, BuiltInParameter.LEVEL_ELEV, StorageType.Double, 0.25);
        Add(wall, BuiltInParameter.WALL_BASE_CONSTRAINT, StorageType.ElementId, baseLevel.Id);
        var terrain = QuadWall(905, [[6, -40, 1.2], [9, -40, 1.2], [9, 40, 1.2], [6, 40, 1.2]],
            [0, 0, 1], (int)BuiltInCategory.OST_Topography);
        Assert.Single(terrain.Geometry!.Faces).PlaneSurface = true;
        var document = terrainVisible ? Document(view, wall, type, material, baseLevel, terrain)
            : Document(view, wall, type, material, baseLevel);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        document.RawData.ViewAmbientFractions = new Dictionary<int, double> { [view.Id] = 0.5 };
        document.RawData.ViewAmbientLight = new Dictionary<int, double> { [view.Id] = 0.75 };

        var section = ElevationPrinter.Collect(document, "section", planeView: view, viewportScale: 50)!;

        var receiver = Assert.Single(section.Faces).Points;
        if (shaded)
        {
            var samples = section.AmbientTones![receiver].Image.Rgb;
            // The upper row sees over the terrain. The two rows straddling the level both receive shade.
            Assert.All(samples[..9], channel => Assert.Equal((byte)255, channel));
            Assert.All(samples[9..], channel => Assert.Equal((byte)191, channel));
        }
        else
            Assert.False(section.AmbientTones?.ContainsKey(receiver) == true);
        Assert.Null(section.FaceFills);
    }

    [Theory]
    [InlineData(2, true, false, false)]
    [InlineData(2, true, false, true)]
    [InlineData(0.5, false, true, false)]
    [InlineData(0.5, false, true, true)]
    [InlineData(-0.5, false, false, false)]
    [InlineData(2, true, false, false, true, true)]
    [InlineData(2, false, false, false, true, false)]
    public void Collect_SamplesPlacedTerrainForCalloutWallFacesBelowTheirBaseLevel(
        double baseElevation, bool wholeFaceShaded, bool partlyShaded, bool partlyCovered,
        bool verticalTerrain = false, bool linkedToPad = false)
    {
        var view = SectionView(900, [10, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 20);
        view.ViewCrop = new(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -3, -1, 3, 3, true);
        var material = new Element { Id = 901, HasShadingAppearance = true, SerializedMaterialTransparency = 0 };
        var type = new Element
        {
            Id = 902, SerializedBasicWallTypeFunction = 1,
            SerializedHostTypeLayers = [new(BitConverter.DoubleToInt64Bits(0.4), 1, -1, material.Id, -1, 0, 1)],
        };
        var wall = QuadWall(903, [[0, -2, 0], [0, 2, 0], [0, 2, 1], [0, -2, 1]], [1, 0, 0]);
        wall.TypeId = type.Id;
        var face = Assert.Single(wall.Geometry!.Faces);
        face.PlaneSurface = true;
        face.RenderStyleId = material.Id;
        var level = new Element { Id = 904, CategoryId = (int)BuiltInCategory.OST_Levels };
        Add(level, BuiltInParameter.LEVEL_ELEV, StorageType.Double, baseElevation);
        Add(wall, BuiltInParameter.WALL_BASE_CONSTRAINT, StorageType.ElementId, level.Id);
        const int topography = (int)BuiltInCategory.OST_Topography;
        var terrain = verticalTerrain
            ? QuadWall(905, [[7, -40, -4], [7, 40, -4], [7, 40, 4], [7, -40, 4]], [1, 0, 0], topography)
            : QuadWall(905, [[6, -40, 2], [9, -40, 2], [9, 40, 2], [6, 40, 2]], [0, 0, 1], topography);
        Assert.Single(terrain.Geometry!.Faces).PlaneSurface = true;
        var pad = new Element { Id = 907, CategoryId = (int)BuiltInCategory.OST_BuildingPad };
        if (linkedToPad) terrain.SerializedSiteBoundary = (908, pad.Id);
        const double coverLeft = -1.75;
        double coverTop = Math.Min(1, baseElevation);
        var cover = QuadWall(906, [[6, coverLeft, -1], [6, 2, -1], [6, 2, coverTop], [6, coverLeft, coverTop]], [1, 0, 0]);
        Assert.Single(cover.Geometry!.Faces).PlaneSurface = true;
        var document = partlyCovered ? Document(view, wall, type, material, level, terrain, pad, cover)
            : Document(view, wall, type, material, level, terrain, pad);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        document.RawData.ViewAmbientFractions = new Dictionary<int, double> { [view.Id] = 0.5 };

        var content = ElevationPrinter.Collect(document, "section", planeView: view, isDetail: true,
            cropWindow: SheetComposer.CropContentRect(view.ViewCrop), viewportScale: 20)!;

        var ring = Assert.Single(content.Faces, projected => Math.Abs(projected.Depth) < 1e-6).Points;
        var wallShade = content.AmbientTones?.GetValueOrDefault(ring);
        Assert.Equal(wholeFaceShaded, wallShade != null);
        var foundationShade = content.ScreenTones?.GetValueOrDefault(ring);
        if (partlyShaded)
        {
            Assert.NotNull(foundationShade);
            Assert.Equal(baseElevation * FeetToMillimetres, foundationShade.Y1, 6);
            Assert.Contains(foundationShade.Image.Rgb, channel => channel < 255);
        }
        else
            Assert.Null(foundationShade);
        var belowBaseShade = foundationShade ?? wallShade;
        if (partlyCovered)
        {
            Assert.NotNull(belowBaseShade?.VisibleRegions);
            Assert.Equal(coverLeft * FeetToMillimetres, belowBaseShade.X1, 6);
        }
        else
            Assert.Null(belowBaseShade?.VisibleRegions);
    }

    [Fact]
    public void ConsolidateCoincident_MergesFourfoldRailingBoards()
    {
        // A railing family drawing one 7178 mm board four times at the same depth: the reference inks it once.
        var edges = new List<ElevationPrinter.CollectedEdge>
        {
            H(0, 7178, 2800, -13053), H(0, 7178, 2800.4, -13053),
            H(0, 7178, 2799.7, -13053), H(0.3, 7178, 2800.1, -13053),
        };

        var merged = ElevationPrinter.ConsolidateCoincident(edges);

        Assert.Single(merged);
        Assert.Equal(0, merged[0].X1, 0);
        Assert.Equal(7178, merged[0].X2, 0);
    }

    [Theory]
    [InlineData(BuiltInCategory.OST_StructuralFraming, false, 0.02, 2)]
    [InlineData(BuiltInCategory.OST_StructuralFraming, false, 0.9, 2)]
    [InlineData(BuiltInCategory.OST_StructuralFraming, false, 1.5, 1)]
    [InlineData(BuiltInCategory.OST_StructuralFraming, true, 0.02, 1)]
    [InlineData(BuiltInCategory.OST_StructuralColumns, false, 0.02, 1)]
    public void ConsolidateCoincident_InksCoincidentFramingEdgesAsOftenAsTheyAreDrawn(
        BuiltInCategory category, bool cut, double separation, int printed)
    {
        // A beam's lower edge drawn twice at one place prints doubled in the reference; only projected framing
        // within a millimetre keeps both, a cut, another category or a wider gap that prints as one stroke collapses.
        var first = H(0, 4000, 1000, -13000) with { CategoryId = (int)category, IsCut = cut };
        var second = first with { Y1 = 1000 + separation, Y2 = 1000 + separation };

        Assert.Equal(printed, ElevationPrinter.ConsolidateCoincident([first, second], strokeWidth: 10).Count);
        Assert.Equal(printed, ElevationPrinter.ConsolidateCoincident([second, first], strokeWidth: 10).Count);
    }

    [Fact]
    public void ConsolidateCoincident_KeepsBothSidesOfFineStairCut()
    {
        var tread = H(0, 342, 700, -12000) with { IsCut = true, CategoryId = (int)BuiltInCategory.OST_StairsTrisers };
        // The far side is seen below the cut, deeper than the cut tread.
        var opposite = tread with { Y1 = 750, Y2 = 750, Depth = -11990, MidDepth = -11990, IsCut = false };
        var duplicate = tread with { CategoryId = (int)BuiltInCategory.OST_StairsRuns };

        // A 50 mm pen prints the two sides as one stroke, so only the fine section keeps both.
        var edges = ElevationPrinter.ConsolidateCoincident([tread, opposite, duplicate], keepFineSectionProfiles: true,
            strokeWidth: 50);

        Assert.Equal(new[] { 700.0, 750.0 }, edges.Select(edge => edge.Y1).Order().ToArray());
        Assert.Single(ElevationPrinter.ConsolidateCoincident([tread, opposite, duplicate], strokeWidth: 50));
    }

    [Theory]
    [InlineData(BuiltInCategory.OST_Doors, 40)]
    [InlineData(BuiltInCategory.OST_StairsRailing, 2.75)]
    public void ConsolidateCoincident_RetainsTheTwoProjectedEdgesOfAVisibleProfile(
        BuiltInCategory category, double separation)
    {
        var outer = new ElevationPrinter.CollectedEdge(0, 0, 0, 2000, 100, 100,
            8, 9, 1000, 0, 0, 200, CategoryId: (int)category);
        var inner = outer with { X1 = separation, X2 = separation, Y1 = 40, Y2 = 1960, FaceA = 9, FaceB = 8,
            Depth = 110, MidDepth = 110 };
        var duplicate = inner with { Y1 = inner.Y2, Y2 = inner.Y1 };
        var unrelated = outer with { X1 = 20, X2 = 20, FaceA = 32, FaceB = 33, Depth = 110, MidDepth = 110 };

        // Under a 50 mm pen all of them print as one stroke, and only a fine section keeps the profile's two edges.
        var fine = ElevationPrinter.ConsolidateCoincident([outer, inner, duplicate, unrelated],
            keepFineSectionProfiles: true, strokeWidth: 50);

        Assert.Equal(new[] { outer, inner }, fine);
        Assert.Equal(outer, Assert.Single(
            ElevationPrinter.ConsolidateCoincident([outer, inner, duplicate, unrelated], strokeWidth: 50)));
    }

    [Theory]
    [InlineData(25, 0, true)]
    [InlineData(20, 0, false)]
    [InlineData(2.75, 0, false)]
    [InlineData(25, 10, true)]
    [InlineData(20, 10, false)]
    public void ConsolidateCoincident_KeepsRailProfileEdgesThatPrintApart(
        double separation, double depthStep, bool keepOpposite)
    {
        var edge = H(0, 2000, 1000, 200) with
        {
            CategoryId = (int)BuiltInCategory.OST_StairsRailing,
            FaceA = 8,
        };
        var opposite = edge with { Y1 = edge.Y1 + separation, Y2 = edge.Y2 + separation, FaceA = 9,
            Depth = 200 + depthStep, MidDepth = 200 + depthStep };
        var duplicate = opposite with { X1 = opposite.X2, X2 = opposite.X1 };

        var result = ElevationPrinter.ConsolidateCoincident([edge, opposite, duplicate], strokeWidth: 20);

        Assert.Equal(keepOpposite ? new[] { edge, opposite } : new[] { edge }, result.OrderBy(line => line.Y1));
    }

    [Fact]
    public void ConsolidateCoincident_KeepsSeparatedAndDeepLines()
    {
        // A 60 mm offset, a 60 mm depth step (a rail in front of its wall) and a short head on a long
        // wall top all stay: only true duplicates collapse, so distinct linework is never lost.
        var wall = H(0, 10000, 0, -13000);
        var apart = H(0, 10000, 60, -13000);
        var deep = H(0, 10000, 0, -13060);
        var head = H(2000, 4000, 0, -13000);

        // A 100 mm pen would print the pair as one stroke, so only the 50 mm limit keeps both.
        Assert.Equal(2, ElevationPrinter.ConsolidateCoincident([wall, apart], strokeWidth: 100).Count);
        Assert.Equal(2, ElevationPrinter.ConsolidateCoincident([wall, deep]).Count);
        Assert.Equal(2, ElevationPrinter.ConsolidateCoincident([wall, head]).Count);
    }

    [Theory]
    [InlineData(40, 10, 0, 2)]
    [InlineData(17, 10, 0, 2)]
    [InlineData(3.2, 10, 0, 1)]
    [InlineData(1.5, 0, 0, 2)]
    [InlineData(0.7, 0, 0, 1)]
    [InlineData(40, 10, 10, 2)]
    [InlineData(17, 10, 40, 2)]
    [InlineData(3.2, 10, 40, 1)]
    public void ConsolidateCoincident_KeepsBothLinesOnlyWhenTheyPrintApart(
        double separation, double strokeWidth, double depthStep, int printed)
    {
        // One line can stand for another only when the two print as one stroke, however far apart they are in depth,
        // and the input order must not choose between them.
        var first = H(0, 2000, 0, -1596);
        var second = H(0, 2000, separation, -1596 + depthStep);

        Assert.Equal(printed,
            ElevationPrinter.ConsolidateCoincident([first, second], strokeWidth: strokeWidth).Count);
        Assert.Equal(printed,
            ElevationPrinter.ConsolidateCoincident([second, first], strokeWidth: strokeWidth).Count);
    }

    [Theory]
    // A 12.7 mm gap prints as two strokes under two 10 mm pens, but as one under 18 mm pens or the mean of 10 and 18.
    [InlineData(12.7, 10, 10, 2)]
    [InlineData(12.7, 18, 18, 1)]
    [InlineData(12.7, 10, 18, 1)]
    [InlineData(15, 10, 18, 2)]
    public void ConsolidateCoincident_JudgesTwoLinesByThePensOfTheirOwnCategories(
        double separation, double firstPen, double secondPen, int printed)
    {
        var first = H(0, 3000, 0, -1000) with { CategoryId = 1 };
        var second = H(0, 3000, separation, -1000) with { CategoryId = 2 };
        Func<ElevationPrinter.CollectedEdge, double> penOf = edge => edge.CategoryId == 1 ? firstPen : secondPen;

        // The pen of the whole view, 18 mm here, is ignored once each category has its own.
        Assert.Equal(printed,
            ElevationPrinter.ConsolidateCoincident([first, second], strokeWidth: 18, strokeOf: penOf).Count);
        Assert.Equal(printed,
            ElevationPrinter.ConsolidateCoincident([second, first], strokeWidth: 18, strokeOf: penOf).Count);
    }

    [Fact]
    public void ConsolidateCoincident_KeepsTheNearerOfLinesThatPrintAsOne()
    {
        var nearer = H(0, 2000, 8, -1596);
        var farther = H(0, 2000, 0, -1586);

        Assert.Equal(nearer, Assert.Single(ElevationPrinter.ConsolidateCoincident([farther, nearer], strokeWidth: 10)));
    }

    [Theory]
    [InlineData("south", 20, 2)]
    [InlineData("iso", 20, 1)]
    [InlineData("iso", 0, 2)]
    public void Collect_KeepsLinesThatPrintApartExceptAcrossDepthsInTheIsometricStandIn(
        string direction, double depthStep, int printed)
    {
        // Two panels leave a 40 mm gap on screen, twice the 0.2 mm outline pen at 1:100, and the right one is farther
        // by the depth step. A view inks both facing jambs. The isometric stand-in for a 3D view applies none of that
        // view's crop or visibility, and there the nearer of two lines at different depths still stands for both.
        bool iso = direction == "iso";
        // In the isometric basis a model step (a, b) moves a vertical line (a - b) * 0.7071 across the screen and
        // (a + b) * 0.5774 into it.
        double a = iso ? (40 / 0.7071068 + depthStep / 0.5773503) / 2 : 40;
        double b = iso ? (depthStep / 0.5773503 - 40 / 0.7071068) / 2 : depthStep;
        Element Panel(int id, double x0, double y0, double x1, double y1) => QuadWall(id,
            [[x0 / FeetToMillimetres, y0 / FeetToMillimetres, 0], [x1 / FeetToMillimetres, y1 / FeetToMillimetres, 0],
                [x1 / FeetToMillimetres, y1 / FeetToMillimetres, 10], [x0 / FeetToMillimetres, y0 / FeetToMillimetres, 10]],
            iso ? [-1, 0, 0] : [0, -1, 0]);
        var left = iso ? Panel(601, 0, 0, 0, 304.8) : Panel(601, -304.8, 0, 0, 0);
        var right = iso ? Panel(602, a, b - 304.8, a, b) : Panel(602, a, b, a + 304.8, b);

        var jambs = ElevationPrinter.Collect(Document(left, right), direction)!.Edges
            .Where(edge => Math.Abs(edge.X1 - edge.X2) < 0.01 && edge.X1 > -5 && edge.X1 < 45)
            .Select(edge => Math.Round(edge.X1)).Order().ToList();

        Assert.Equal(printed == 2 ? new[] { 0.0, 40.0 } : new[] { 0.0 }, jambs);
    }

    [Theory]
    // The jambs of two framing members stand 12.7 mm apart: the 0.1 mm pen of framing prints them apart at 1:100, the
    // 0.18 mm pen of walls would print them as one stroke.
    [InlineData(12.7, 2)]
    [InlineData(8, 1)]
    public void Collect_JudgesWhetherTwoLinesPrintApartByThePenOfTheirOwnCategory(double gap, int printed)
    {
        Element Panel(int id, double x0, double x1) => QuadWall(id,
            [[x0 / FeetToMillimetres, 0, 0], [x1 / FeetToMillimetres, 0, 0],
                [x1 / FeetToMillimetres, 0, 10], [x0 / FeetToMillimetres, 0, 10]],
            [0, -1, 0], (int)BuiltInCategory.OST_StructuralFraming);
        var document = Document(Panel(601, -304.8, 0), Panel(602, gap, gap + 304.8));
        document.RawData.GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
        {
            [1] = ((int)BuiltInCategory.OST_Walls, -1, 1, 2, 0, 0),
            [2] = ((int)BuiltInCategory.OST_StructuralFraming, -1, 1, 1, 0, 0),
        };
        document.RawData.PenWidthTable = (new Dictionary<int, double[]>
        {
            [100] = [0.1 / FeetToMillimetres, 0.18 / FeetToMillimetres],
        }, []);

        var jambs = ElevationPrinter.Collect(document, "south")!.Edges
            .Where(edge => Math.Abs(edge.X1 - edge.X2) < 0.01 && edge.X1 > -5 && edge.X1 < gap + 5).ToList();

        Assert.Equal(printed, jambs.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConsolidateCoincident_InksTheHeavierOfCutLinesAtOneDepth(bool heavyFirst)
    {
        // Two elements cut along one line: neither is nearer, so the pen must not depend on the input order.
        var light = H(0, 2000, 0, -1596) with { IsCut = true, CategoryId = (int)BuiltInCategory.OST_Floors };
        var heavy = light with { CategoryId = (int)BuiltInCategory.OST_Walls };
        double Pen(ElevationPrinter.CollectedEdge edge) => edge.CategoryId == heavy.CategoryId ? 50 : 18;
        List<ElevationPrinter.CollectedEdge> edges = heavyFirst ? [heavy, light] : [light, heavy];

        Assert.Equal(heavy, Assert.Single(ElevationPrinter.ConsolidateCoincident(edges, strokeWidth: 10, cutWidth: Pen)));
    }

    [Fact]
    public void ConsolidateCoincident_KeepsTheNearerCutLineAtDifferentDepths()
    {
        var nearer = H(0, 2000, 0, -1596) with { IsCut = true, CategoryId = (int)BuiltInCategory.OST_Floors };
        var farther = H(0, 2000, 0, -1586) with { IsCut = true, CategoryId = (int)BuiltInCategory.OST_Walls };
        double Pen(ElevationPrinter.CollectedEdge edge) => edge.CategoryId == farther.CategoryId ? 50 : 18;

        Assert.Equal(nearer, Assert.Single(ElevationPrinter.ConsolidateCoincident([farther, nearer], cutWidth: Pen)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConsolidateCoincident_AtOneDepthKeepsTheLongerOfLinesThatPrintAsOne(bool longerFirst)
    {
        // A curtain panel edge 5.5 mm beside a mullion edge at one depth: one stroke stands for both, and the
        // longer line loses the least ink.
        var mullion = new ElevationPrinter.CollectedEdge(2898.406, 0, 2898.406, 3000, -11581.93, -11581.93,
            2, -1, 1000, 0, 0, 0, CategoryId: (int)BuiltInCategory.OST_CurtainWallMullions);
        var panel = mullion with { X1 = 2892.856, X2 = 2892.856, Y1 = 40, Y2 = 2980, FaceA = 1,
            CategoryId = (int)BuiltInCategory.OST_CurtainWallPanels };
        List<ElevationPrinter.CollectedEdge> edges = longerFirst ? [mullion, panel] : [panel, mullion];

        Assert.Equal(mullion, Assert.Single(ElevationPrinter.ConsolidateCoincident(edges, strokeWidth: 10)));
    }

    [Fact]
    public void ConsolidateCoincident_GivesOneResultForEveryInputOrder()
    {
        // Equal depths everywhere: two coincident copies of two categories, one reversed copy and two lines apart.
        var wall = H(0, 2000, 0, 500) with { CategoryId = (int)BuiltInCategory.OST_Walls };
        var floor = wall with { CategoryId = (int)BuiltInCategory.OST_Floors, FaceA = 1 };
        var reversed = wall with { X1 = 2000, X2 = 0, FaceA = 2 };
        var above = H(0, 2000, 300, 500) with { FaceA = 3 };
        var below = H(0, 2000, -300, 500) with { FaceA = 4 };

        AssertSameForEveryOrder([wall, floor, reversed, above, below],
            edges => ElevationPrinter.ConsolidateCoincident(edges, strokeWidth: 10));
    }

    [Fact]
    public void MergeOverlaps_GivesOneResultForEveryInputOrder()
    {
        // Two spans that start together carry different attributes, a far span shares their line, and another
        // line has the same depth.
        var start = H(0, 1000, 0, 500) with { CategoryId = (int)BuiltInCategory.OST_Walls };
        var sameStart = start with { X2 = 600, MidDepth = 505, FaceA = 1,
            CategoryId = (int)BuiltInCategory.OST_Floors };
        var farOnTheSameLine = start with { X1 = 5000, X2 = 6000, FaceA = 2 };
        var otherLine = H(0, 1000, 300, 500) with { FaceA = 3 };

        AssertSameForEveryOrder([start, sameStart, farOnTheSameLine, otherLine],
            edges => ElevationPrinter.MergeOverlaps(edges));
    }

    [Fact]
    public void MergeOverlaps_GivesOneResultForEveryOrderOfCutsWithEqualPens()
    {
        var wall = H(0, 1000, 0, 500) with { IsCut = true, CategoryId = (int)BuiltInCategory.OST_Walls };
        var floor = wall with { CategoryId = (int)BuiltInCategory.OST_Floors };
        var thin = wall with { X1 = 400, X2 = 1400, CategoryId = (int)BuiltInCategory.OST_Roofs };

        AssertSameForEveryOrder([wall, floor, thin], edges => ElevationPrinter.MergeOverlaps(edges,
            edge => edge.CategoryId == thin.CategoryId ? 0.18 : 0.5));
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(5, false)]
    [InlineData(10, false)]
    [InlineData(20, false)]
    [InlineData(40, false)]
    [InlineData(80, false)]
    [InlineData(0, true)]
    [InlineData(40, true)]
    public void Collect_PrintsTheSameLinesBesideUnrelatedElements(int unrelated, bool reversed)
    {
        // Two overlapping panels 5.5 mm apart in one plane: their jambs print as one stroke. Which jamb prints
        // must follow from the two panels, not from how many other panels stand on that plane or who comes first.
        var view = SectionView(900, [0, 0, 0]);
        const double shift = 5.5 / FeetToMillimetres;
        Element Panel(int id, double left, double bottom, double top) => QuadWall(id,
            [[-2, left, bottom], [-2, left + 1, bottom], [-2, left + 1, top], [-2, left, top]], [1, 0, 0],
            (int)BuiltInCategory.OST_GenericModel);
        List<(double, double, double, double)> Printed(int others, bool swap)
        {
            var pair = new[] { Panel(901, 1, 0, 3), Panel(902, 1 + shift, 0.05, 2.95) };
            if (swap) Array.Reverse(pair);
            var elements = new List<Element> { view };
            elements.AddRange(pair);
            elements.AddRange(Enumerable.Range(0, others).Select(i => Panel(1000 + i, 10 + 3 * i, 0, 3)));
            // At 1:100 the default 0.1 mm pen is 10 mm of the model.
            return ElevationPrinter.Collect(Document(elements.ToArray()), "section", planeView: view,
                    viewportScale: 100)!.Edges
                .Where(edge => Math.Max(edge.X1, edge.X2) < 5 * FeetToMillimetres)
                .Select(edge => (Math.Round(Math.Min(edge.X1, edge.X2), 3), Math.Round(Math.Min(edge.Y1, edge.Y2), 3),
                    Math.Round(Math.Max(edge.X1, edge.X2), 3), Math.Round(Math.Max(edge.Y1, edge.Y2), 3)))
                .Order().ToList();
        }

        var alone = Printed(0, false);
        Assert.Single(alone, line => line.Item1 == line.Item3 && line.Item1 < 1.5 * FeetToMillimetres);
        Assert.Equal(alone, Printed(unrelated, reversed));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConsolidateCoincident_AtOneDepthKeepsTheCutOfCoincidentLines(bool cutFirst)
    {
        var cut = H(0, 2000, 0, 500) with { IsCut = true };
        var projected = cut with { IsCut = false };
        List<ElevationPrinter.CollectedEdge> edges = cutFirst ? [cut, projected] : [projected, cut];

        Assert.Equal(cut, Assert.Single(ElevationPrinter.ConsolidateCoincident(edges)));
    }

    [Fact]
    public void Collect_PaintsFacesAtOneDepthInTheOrderOfTheirElements()
    {
        // Later fills cover earlier ones, so faces at one depth must not trade places when others join the view.
        var view = SectionView(900, [0, 0, 0]);
        var elements = new List<Element> { view };
        elements.AddRange(Enumerable.Range(0, 40).Select(i => QuadWall(1000 + i,
            [[-2, 2 * i, 0], [-2, 2 * i + 1, 0], [-2, 2 * i + 1, 3], [-2, 2 * i, 3]], [1, 0, 0],
            (int)BuiltInCategory.OST_GenericModel)));

        var content = ElevationPrinter.Collect(Document(elements.ToArray()), "section", planeView: view)!;

        var painted = content.Faces.Select(face => face.Points.Min(point => point.X)).ToList();
        Assert.Equal(40, painted.Count);
        Assert.Equal(painted.Order(), painted);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(14)]
    [InlineData(16)]
    [InlineData(20)]
    [InlineData(25)]
    [InlineData(30)]
    [InlineData(47)]
    [InlineData(90)]
    public void Collect_NamesALevelHeightByItsFirstElement(int others)
    {
        // Several levels share one height; levels at other heights must not change whose name prints there.
        var elements = new List<Element> { WallWithFace(600) };
        elements.AddRange(Enumerable.Range(1, others).Select(i => ProjectLevel(800 + i, $"Other {i}", others + 1 - i)));
        elements.Insert(1 + others / 3, ProjectLevel(700, "First", 0));
        elements.AddRange(Enumerable.Range(1, 3).Select(i => ProjectLevel(700 + i, $"Same {i}", 0)));

        var content = ElevationPrinter.Collect(Document(elements.ToArray()), "south")!;

        Assert.Equal("First", Assert.Single(content.Levels, level => level.Y == 0).Label);
    }

    [Theory]
    [InlineData(14)]
    [InlineData(20)]
    [InlineData(30)]
    [InlineData(47)]
    public void Collect_PaintsCoincidentGridsInElementOrder(int others)
    {
        // The later bubble covers the earlier one, so grids at one place must not trade places when others join.
        static Element Grid(int id, string name, double x) => new()
        {
            Id = id, Name = name, CategoryId = (int)BuiltInCategory.OST_Grids,
            Location = new LocationCurve { CurveType = "Line", StartPoint = [x, 0, 0], EndPoint = [x, 1, 0] },
        };
        var elements = new List<Element> { WallWithFace(600) };
        elements.AddRange(Enumerable.Range(1, others).Select(i => Grid(800 + i, $"Other {i}", others + 1 - i)));
        elements.Insert(1 + others / 3, Grid(700, "First", 0));
        elements.AddRange(Enumerable.Range(1, 3).Select(i => Grid(700 + i, $"Same {i}", 0)));

        var content = ElevationPrinter.Collect(Document(elements.ToArray()), "south")!;

        Assert.Equal(["First", "Same 1", "Same 2", "Same 3"],
            content.Grids.Where(grid => grid.X == 0).Select(grid => grid.Name));
    }

    private static void AssertSameForEveryOrder(List<ElevationPrinter.CollectedEdge> edges,
        Func<List<ElevationPrinter.CollectedEdge>, List<ElevationPrinter.CollectedEdge>> print)
    {
        var expected = print([.. edges]);
        foreach (var order in Permutations(edges))
            Assert.Equal(expected, print(order));
    }

    private static IEnumerable<List<T>> Permutations<T>(List<T> items)
    {
        if (items.Count <= 1)
        {
            yield return [.. items];
            yield break;
        }
        for (int i = 0; i < items.Count; i++)
        {
            var rest = new List<T>(items);
            rest.RemoveAt(i);
            foreach (var tail in Permutations(rest))
                yield return [items[i], .. tail];
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Collect_InksTheNearestOfTheEdgesThatShareAProjection(bool farFirst)
    {
        // Two panels project onto one outline and a larger one stands between them: it hides only the far copy.
        var view = SectionView(900, [0, 0, 0]);
        Element Panel(int id, double depth, double left, double right, double bottom, double top) => QuadWall(id,
            [[-depth, left, bottom], [-depth, right, bottom], [-depth, right, top], [-depth, left, top]], [1, 0, 0],
            (int)BuiltInCategory.OST_GenericModel);
        var near = Panel(901, 2, 1, 3, 0, 2);
        var between = Panel(902, 4, 0, 4, -1, 3);
        var far = Panel(903, 6, 1, 3, 0, 2);
        var document = farFirst ? Document(view, far, between, near) : Document(view, near, between, far);

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        // The two jambs of the near panel.
        Assert.Equal(new[] { FeetToMillimetres, 3 * FeetToMillimetres }, content.Edges
            .Where(edge => Math.Abs(edge.X1 - edge.X2) < 1e-6 && edge.MidDepth < 3 * FeetToMillimetres)
            .Select(edge => edge.X1).Order());
    }

    [Theory]
    [InlineData(true, 2)]
    [InlineData(false, 5)]
    // The pile as the element's own geometry: the patches of its cylinder carry the face they were cut from, no mesh marker.
    // Those of a pile or a column are drawn, as the facets of a placed symbol were; those of any other category stay out.
    [InlineData(true, 2, BuiltInCategory.OST_StructuralFoundation, true)]
    [InlineData(true, 2, BuiltInCategory.OST_StructuralColumns, true)]
    [InlineData(true, 0, BuiltInCategory.OST_GenericModel, true)]
    public void Collect_InksOnlyTheSilhouetteOfATessellatedCylinder(bool cylinder, int jambs,
        BuiltInCategory category = BuiltInCategory.OST_GenericModel, bool ownFaces = false)
    {
        // The side of a round pile: two halves of one cylinder, each in flat facets, meeting in front of the viewer.
        // The facet joints and the joint of the halves are no edges of the model; a prism of the same shape has them.
        var view = SectionView(900, [0, 0, 0]);
        const double radius = 1, x = -5, y = 5;
        double[] At(double degrees, double z) =>
            [x + radius * Math.Cos(degrees * Math.PI / 180), y + radius * Math.Sin(degrees * Math.PI / 180), z];
        GeoFace Facet(double from, uint marker)
        {
            var facet = new GeoFace
            {
                OuterVertices = [At(from, 0), At(from + 36, 0), At(from + 36, 4), At(from, 4)],
                Normal = [Math.Cos((from + 18) * Math.PI / 180), Math.Sin((from + 18) * Math.PI / 180), 0],
                GeometryNode = 16, MeshMarker = marker,
            };
            if (!ownFaces) return facet;
            facet.MeshMarker = 0;
            facet.SourceFace = marker;
            facet.CurvedSurface = true;
            facet.AnalyticCylinderOrigin = [x, y, 0];
            facet.AnalyticCylinderAxis = [0, 0, 1];
            facet.AnalyticCylinderReferenceDirection = [1, 0, 0];
            facet.AnalyticCylinderRadius = radius;
            return facet;
        }
        var geometry = new GeometryData
        {
            Faces = [Facet(-108, 20), Facet(-72, 20), Facet(-36, 20), Facet(0, 19), Facet(36, 19), Facet(72, 19)],
        };
        BrFace Half(int marker, double angle) => new()
        {
            Marker = marker, SurfaceKind = SurfaceKind.Cylinder, Loops = [],
            Cylinder = new CylinderSurface
            {
                Radius = radius, Origin = [x, y, 0], Axis = [0, 0, 1], Ref = [1, 0, 0], UScale = radius,
                AngleLo = angle, AngleHi = angle + Math.PI, HeightLo = 0, HeightHi = 4,
            },
        };
        if (cylinder) geometry.MeshNodes = [new GeometryNode(16, 0, [Half(19, 0), Half(20, Math.PI)], 5)];
        var pile = new Element { Id = 901, CategoryId = (int)category, Geometry = geometry };

        var content = ElevationPrinter.Collect(Document(view, pile), "section", planeView: view);

        if (jambs == 0) { Assert.Null(content); return; }
        Assert.Equal(jambs, content!.Edges.Count(edge => Math.Abs(edge.X1 - edge.X2) < 1e-6));
    }

    [Theory]
    [InlineData(false)]
    // The file gives the two halves of a cylinder parameters that differ in the last bit.
    [InlineData(true)]
    // A pile, and members that place the facets of their family symbol instead of keeping their own faces.
    [InlineData(false, BuiltInCategory.OST_StructuralFoundation)]
    [InlineData(false, BuiltInCategory.OST_StructuralFoundation, true)]
    [InlineData(false, BuiltInCategory.OST_StructuralFraming, true)]
    public void Collect_InksARoundMemberAtItsFullWidthWhenTheFacetsBesideTheSilhouetteTurnSteeply(
        bool halvesDifferInTheLastBit, BuiltInCategory category = BuiltInCategory.OST_StructuralColumns,
        bool placed = false)
    {
        // A column of twelve facets, joints every 30 degrees, seen along the x axis: the silhouette joints lie at 90 and
        // 270 degrees, between facets turned only 15 degrees from the view plane. The joints between the facets and
        // the joint of the two halves meet in front of the viewer; none of them is an edge of the model.
        var view = SectionView(900, [0, 0, 0]);
        const double radius = 1, x = -5, y = 5;
        double[] At(double degrees, double z) =>
            [x + radius * Math.Cos(degrees * Math.PI / 180), y + radius * Math.Sin(degrees * Math.PI / 180), z];
        var facets = new List<GeoFace>();
        for (int i = 0; i < 12; i++)
        {
            double from = 30 * i;
            facets.Add(new GeoFace
            {
                OuterVertices = [At(from, 0), At(from + 30, 0), At(from + 30, 4), At(from, 4)],
                Normal = [Math.Cos((from + 15) * Math.PI / 180), Math.Sin((from + 15) * Math.PI / 180), 0],
                GeometryNode = 16, SourceFace = i < 6 ? 19u : 20u, CurvedSurface = true,
                AnalyticCylinderOrigin = [x, y, 0], AnalyticCylinderAxis = [0, 0, 1],
                AnalyticCylinderReferenceDirection = [1, 0, 0], AnalyticCylinderRadius = radius,
            });
            if (!placed) continue;
            facets[i].MeshMarker = facets[i].SourceFace;
            facets[i].SourceFace = 0;
            facets[i].CurvedSurface = false;
        }
        BrFace Half(int marker, double angle, double halfRadius) => new()
        {
            Marker = marker, SurfaceKind = SurfaceKind.Cylinder, Loops = [],
            Cylinder = new CylinderSurface
            {
                Radius = halfRadius, Origin = [x, y, 0], Axis = [0, 0, 1], Ref = [1, 0, 0], UScale = halfRadius,
                AngleLo = angle, AngleHi = angle + Math.PI, HeightLo = 0, HeightHi = 4,
            },
        };
        var geometry = new GeometryData
        {
            Faces = facets,
            MeshNodes = [new GeometryNode(16, 0, [Half(19, 0, radius),
                Half(20, Math.PI, halvesDifferInTheLastBit ? Math.BitIncrement(radius) : radius)], 5)],
        };
        var member = new Element { Id = 901, CategoryId = (int)category, Geometry = geometry };

        var content = ElevationPrinter.Collect(Document(view, member), "section", planeView: view)!;

        var lines = content.Edges.Where(edge => Math.Abs(edge.X1 - edge.X2) < 1e-6).Select(edge => Math.Round(edge.X1, 3))
            .Distinct().Order().ToArray();
        Assert.Equal(2, lines.Length);
        Assert.Equal(2 * radius * FeetToMillimetres, lines[1] - lines[0], 3);
    }

    private static Element DatumLevel(int id, string name, double elevationFeet, double[] envelope)
    {
        var level = Level(id, name, elevationFeet, "Level");
        level.LevelPlane = new GridPlaneData(envelope, [100, 200, elevationFeet], [1, 0, 0], [0, 1, 0]);
        return level;
    }

    [Fact]
    public void Collect_SpansLevelLinesByDatumEnvelope()
    {
        // A level line spans its datum envelope projected on the view's right axis (south looks along
        // +Y, so the envelope's U range at the plane origin maps straight to X); without a decoded
        // plane the line spans the content like before.
        var document = Document(
            WallWithFace(600),
            DatumLevel(700, "Wide", 0, [-10, 0, 20, 5]),
            ProjectLevel(701, "Plain", 3.28084));

        var content = ElevationPrinter.Collect(document, "south")!;

        Assert.Equal(2, content.Levels.Count);
        var wide = content.Levels[0];
        Assert.Equal("Wide", wide.Label);
        // Envelope U -10..20 ft about origin X 100 ft, in millimetres.
        Assert.Equal((100 - 10) * FeetToMillimetres, wide.X0, 3);
        Assert.Equal((100 + 20) * FeetToMillimetres, wide.X1, 3);
        var plain = content.Levels[1];
        Assert.Equal("Plain", plain.Label);
        Assert.Equal(content.MinX, plain.X0, 6);
        Assert.Equal(content.MaxX, plain.X1, 6);
    }

    [SkippableFact]
    public void SampleFile_DecodesLevelDatumPlanes()
    {
        string? path = TestFiles.TryFind("Test_2022.rvt");
        if (path == null) throw new SkipException("Private fixture 'Test_2022.rvt' is not available.");
        var document = RvtDocument.Open(path);

        var levels = document.Elements
            .Where(e => e.CategoryId == (int)BuiltInCategory.OST_Levels && e.RootClassName == "Level")
            .ToList();
        Assert.NotEmpty(levels);
        // Every project level decoded its datum plane with a finite envelope, origin and axes.
        foreach (var level in levels)
        {
            Assert.NotNull(level.LevelPlane);
            var plane = level.LevelPlane!;
            Assert.Equal(4, plane.Envelope.Length);
            Assert.Equal(3, plane.Origin.Length);
            Assert.All(plane.Envelope.Concat(plane.Origin).Concat(plane.XVector).Concat(plane.YVector),
                v => Assert.True(double.IsFinite(v)));
        }
        // The sample's Foundation datum runs past the building, the way the reference draws it.
        var widest = levels.MaxBy(e => e.LevelPlane!.Envelope[2] - e.LevelPlane!.Envelope[0])!;
        Assert.True(widest.LevelPlane!.Envelope[2] - widest.LevelPlane!.Envelope[0] > 150,
            $"widest level span is {widest.LevelPlane.Envelope[2] - widest.LevelPlane.Envelope[0]:0.#} ft");
    }

    [SkippableFact]
    public void SampleFile_ResolvesGridCenterDashes()
    {
        string? path = TestFiles.TryFind("Test_2022.rvt");
        if (path == null) throw new SkipException("Private fixture 'Test_2022.rvt' is not available.");
        var document = RvtDocument.Open(path);

        // The grid type's center-segment style decodes to the file's "Grid Line" pattern,
        // the coarse [36 9 9 9] pt dash the reference draws.
        Assert.True(LinePatterns.TryGetGridDashes(document, out double[] dashes));
        Assert.Equal(new[] { 36.0, 9.0, 9.0, 9.0 }, dashes);
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    public void Collect_ClipsOnlyTheOverlappedPartOfAMatchingCoplanarWall(
        bool samePlane, bool sameType, bool sameMaterial)
    {
        var view = SectionView(900, [0, 0, 0]);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, 3);
        view.ViewCrop = new ViewCropFrame(0, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -3, -1, 5, 4, true);
        var wall = QuadWall(901, [[-4, -2, 1], [-4, 4, 1], [-4, 4, 2], [-4, -2, 2]], [1, 0, 0]);
        wall.TypeId = 910;
        wall.Geometry!.Faces[0].PlaneSurface = true;
        wall.Geometry.Faces[0].RenderStyleId = 920;
        double x = samePlane ? -4 : -5;
        var covering = QuadWall(902, [[x, 0, 0], [x, 2, 0], [x, 2, 3], [x, 0, 3]], [1, 0, 0]);
        covering.TypeId = sameType ? wall.TypeId : 911;
        covering.Geometry!.Faces[0].PlaneSurface = true;
        covering.Geometry.Faces[0].RenderStyleId = sameMaterial ? 920 : 921;
        var document = Document(view, wall, covering);
        document.RawData.OpaquePlanViews = new HashSet<int> { view.Id };
        document.RawData.OpaqueViewsWithSurfacePatterns = new HashSet<int> { view.Id };

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;
        var bottom = content.Edges.Where(edge => edge.CategoryId == (int)BuiltInCategory.OST_Walls
                && Math.Abs(edge.Y1 - FeetToMillimetres) < 1e-6 && Math.Abs(edge.Y2 - FeetToMillimetres) < 1e-6)
            .Select(edge => (Math.Round(Math.Min(edge.X1, edge.X2) / FeetToMillimetres, 6),
                Math.Round(Math.Max(edge.X1, edge.X2) / FeetToMillimetres, 6)))
            .OrderBy(span => span.Item1).ToArray();

        var expected = samePlane && sameType && sameMaterial ? new[] { (-2d, 0d), (2d, 4d) } : [(-2d, 4d)];
        Assert.Equal(expected, bottom);
    }

    [Fact]
    public void Collect_MergesOverlappingCoplanarEdges()
    {
        // Two overlapping coplanar quads: the shared stretch is inked once, not twice.
        var document = Document(
            QuadWall(600, [[0, 0, 0], [4, 0, 0], [4, 0, 3], [0, 0, 3]], [0, 1, 0]),
            QuadWall(601, [[2, 0, 0], [6, 0, 0], [6, 0, 3], [2, 0, 3]], [0, 1, 0]));

        var content = ElevationPrinter.Collect(document, "south")!;

        Assert.Equal(2, content.Faces.Count);
        Assert.Equal(6, content.Edges.Count);
    }

    [Fact]
    public void DrawContent_ClipsEdgesToTheCropRect()
    {
        // A second wall far to the right of the crop rectangle contributes fills but no ink.
        var document = Document(
            QuadWall(600, [[0, 0, 0], [4, 0, 0], [4, 0, 3], [0, 0, 3]], [0, 1, 0]),
            QuadWall(601, [[40, 0, 0], [44, 0, 0], [44, 0, 3], [40, 0, 3]], [0, 1, 0]));
        var content = ElevationPrinter.Collect(document, "south")!;
        Assert.Equal(8, content.Edges.Count);
        var pdf = new PdfDocument();
        PdfPage page = pdf.AddPage(PdfPageSize.A1.Landscape);

        ElevationPrinter.DrawContent(page, content, 100, 10, 10, 1, null, (0, 0, 5000, 3000));
        using var stream = new MemoryStream();
        pdf.Save(stream);
        string text = PdfTestContent.Read(stream.ToArray());

        Assert.Equal(4, CountOccurrences(text, " l S"));
    }

    private static int CountOccurrences(string text, string value)
    {
        int count = 0, index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }
        return count;
    }

    [Fact]
    public void SheetComposer_DrawsAnElevationViewport()
    {
        var sheet = new Element { Id = 100, CategoryId = (int)BuiltInCategory.OST_Sheets };
        Add(sheet, BuiltInParameter.SHEET_NUMBER, StorageType.String, "A103");
        Add(sheet, BuiltInParameter.SHEET_NAME, StorageType.String, "Elevations");
        var title = new Element
        {
            Id = 301,
            CategoryId = (int)BuiltInCategory.OST_TitleBlocks,
            SerializedOwnerDbViewId = 100,
            TypeId = 300,
        };
        var type = new Element
        {
            Id = 300,
            CategoryId = (int)BuiltInCategory.OST_TitleBlocks,
            BoundingBox = [0, 0, 0, 841 / FeetToMillimetres, 594 / FeetToMillimetres, 0],
        };
        var viewport = new Element
        {
            Id = 700,
            CategoryId = (int)BuiltInCategory.OST_Viewports,
            SerializedOwnerDbViewId = 100,
            ViewportViewId = 400,
            ViewportOffset = [400 / FeetToMillimetres, 300 / FeetToMillimetres, 0],
        };
        var document = Document(sheet, title, type, viewport, ElevationView(400, "South", 100), WallWithFace(600));

        PdfDocument pdf = SheetComposer.Render(document, 100);
        using var stream = new MemoryStream();
        pdf.Save(stream);
        string text = PdfTestContent.Read(stream.ToArray());

        Assert.Contains(" l ", text);
    }
}
