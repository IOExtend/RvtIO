using System.Globalization;
using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Pdf;
using RvtIO.Print;
using Xunit;
using Xunit.Sdk;

namespace RvtIO.Tests;

/// <summary>The sheet composer (src/RvtIO/Print/SheetComposer): the page from the title block extent, the viewports
/// placed at their stored offset and the plan drawn for them.</summary>
public class SheetComposerTests
{
    private const double FeetToMillimetres = 304.8;

    private static void Add(Element element, BuiltInParameter id, StorageType storage, object value) =>
        element.Parameters.Add(BipHelpers.MakeBipParam((int)id, id.ToString(), storage, value));

    private static Element Sheet(int id, string number, string name)
    {
        var sheet = new Element { Id = id, CategoryId = (int)BuiltInCategory.OST_Sheets };
        Add(sheet, BuiltInParameter.SHEET_NUMBER, StorageType.String, number);
        Add(sheet, BuiltInParameter.SHEET_NAME, StorageType.String, name);
        return sheet;
    }

    private static Element TitleBlock(int id, int owner, int typeId) => new()
    {
        Id = id,
        CategoryId = (int)BuiltInCategory.OST_TitleBlocks,
        SerializedOwnerDbViewId = owner,
        TypeId = typeId,
    };

    private static Element TitleBlockType(int id) => new()
    {
        Id = id,
        CategoryId = (int)BuiltInCategory.OST_TitleBlocks,
        BoundingBox = [0, 0, 0, 841 / FeetToMillimetres, 594 / FeetToMillimetres, 0],
    };

    private static Element Viewport(int id, int owner, int viewId, double x, double y) => new()
    {
        Id = id,
        CategoryId = (int)BuiltInCategory.OST_Viewports,
        SerializedOwnerDbViewId = owner,
        ViewportViewId = viewId,
        ViewportOffset = [x / FeetToMillimetres, y / FeetToMillimetres, 0],
    };

    private static Element View(int id, string name, int levelId)
    {
        var view = new Element { Id = id, CategoryId = (int)BuiltInCategory.OST_Views, NativeRecordClass = 1005 };
        Add(view, BuiltInParameter.VIEW_NAME, StorageType.String, name);
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        Add(view, BuiltInParameter.LEVEL_ELEV, StorageType.Double, 0.0);
        return view;
    }

    private static Element Level(int id, string name) 
    {
        var level = new Element { Id = id, CategoryId = (int)BuiltInCategory.OST_Levels, Name = name };
        Add(level, BuiltInParameter.LEVEL_ELEV, StorageType.Double, 0.0);
        return level;
    }

    [Theory]
    [InlineData("DBViewAnonDrafting")]
    [InlineData("DBViewLegend")]
    public void Render_DraftingViewportUsesItsSavedOriginCropAndModelPens(string viewClass)
    {
        var sheet = Sheet(100, "S203", "Details");
        var view = View(30, "Drafting", 0);
        view.NativeRootClassName = viewClass;
        view.ViewCrop = new(2, 3, 0, [1, 0, 0], [0, 1, 0], [0, 0, -1], 0, 0, 4, 3, true);
        var viewport = Viewport(31, sheet.Id, view.Id, 100, 120);
        var line = Curve(40, view.Id, new LocationCurve { StartPoint = [2, 3, 0], EndPoint = [4, 4, 0] });
        var hidden = Curve(41, view.Id, new LocationCurve { StartPoint = [2, 3, 0], EndPoint = [5, 5, 0] });
        var otherView = Curve(42, view.Id + 1, new LocationCurve { StartPoint = [2, 3, 0], EndPoint = [3, 5, 0] });
        var arc = Curve(43, view.Id, null);
        arc.NativeModelArc = new()
        {
            CurveType = "Arc", ArcCenter = [2, 3, 0], ArcRadius = 1,
            ArcXDirection = [1, 0, 0], ArcYDirection = [0, 1, 0], ArcEndParameter = Math.PI / 2,
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [sheet, TitleBlock(51, sheet.Id, 50), TitleBlockType(50), view, viewport, line, hidden, otherView, arc],
            ViewHiddenElements = new Dictionary<int, HashSet<int>> { [view.Id] = [hidden.Id] },
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)> { [70] = (71, -1, 1, 1, 255, -3000010) },
            PenWidthTable = (new Dictionary<int, double[]> { [100] = [0.5 / 864] }, [2 / 864.0]),
        });

        var page = Assert.Single(SheetComposer.Render(document, sheet.Id).Pages);
        Assert.Contains("283.4646 340.1575 34.56 25.92 re W n", page.Content);
        Assert.Contains("0.5 w", page.Content);
        Assert.Contains("1 0 0 RG", page.Content);
        Assert.Contains("283.4646 340.1575 m 300.7446 348.7975 l S", page.Content);
        Assert.Contains("292.1046 340.1575 m ", page.Content);
        Assert.DoesNotContain("309.3846 357.4375 l S", page.Content);
        Assert.DoesNotContain("292.1046 357.4375 l S", page.Content);

        static Element Curve(int id, int owner, LocationCurve? location)
        {
            var e = new Element { Id = id, SerializedOwnerDbViewId = owner, NativeRootClassName = "CurveElem",
                CategoryId = (int)BuiltInCategory.OST_Lines, Location = location };
            Add(e, BuiltInParameter.BUILDING_CURVE_GSTYLE, StorageType.ElementId, 70);
            return e;
        }
    }

    [Theory]
    [InlineData(105, 1)]
    [InlineData(500, 0)]
    public void Render_ViewReachingOntoAnotherGoesOverItAsAnOverlay(double secondX, int overlays)
    {
        var sheet = Sheet(100, "S203", "Massing");
        var wall = Wall(600, 500, 0, 0, 5000, 0);
        wall.Geometry = new() { Faces = [new() { Normal = [0, -1, 0], OuterVertices = [[0, 0, 0], [16, 0, 0], [16, 0, 9], [0, 0, 9]] }] };
        var elements = new List<Element> { sheet, TitleBlock(51, sheet.Id, 50), TitleBlockType(50), Level(500, "Level 1"), wall };
        foreach (var (id, x) in new[] { (30, 100.0), (35, secondX) })
        {
            var view = View(id, "3D " + id, 0);
            view.NativeRootClassName = "DBView3d";
            elements.AddRange([view, Viewport(id + 1, sheet.Id, id, x, 120)]);
        }
        var document = RvtDocument.FromInfo(new RevitFileInfo { Elements = elements });

        var page = Assert.Single(SheetComposer.Render(document, sheet.Id).Pages);

        Assert.Equal(overlays, page.Overlays.Count);
        // Only the later view is lifted: the first one has drawn its white faces before the lifted stretch.
        foreach (var overlay in page.Overlays)
        {
            Assert.Contains("1 1 1 rg", page.Content[..overlay.Start]);
            Assert.Contains("1 1 1 rg", page.Content.Substring(overlay.Start, overlay.Length));
        }
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(null, false)]
    public void Render_DraftingViewportDrawsItsDetailItemsInTheStoredOrder(bool? lineFirst, bool maskOverLine)
    {
        var sheet = Sheet(100, "S203", "Details");
        var view = View(30, "Drafting", 0);
        view.NativeRootClassName = "DBViewAnonDrafting";
        view.ViewCrop = new(2, 3, 0, [1, 0, 0], [0, 1, 0], [0, 0, -1], 0, 0, 4, 3, true);
        var line = new Element
        {
            Id = 40, SerializedOwnerDbViewId = view.Id, NativeRootClassName = "CurveElem",
            CategoryId = (int)BuiltInCategory.OST_Lines, Location = new() { StartPoint = [2, 3, 0], EndPoint = [4, 4, 0] },
        };
        var mask = new Element
        {
            Id = 41, SerializedOwnerDbViewId = view.Id, CategoryId = (int)BuiltInCategory.OST_DetailComponents,
            Transform = new() { Origin = [2, 3, 0], BasisX = [1, 0, 0], BasisY = [0, 1, 0], BasisZ = [0, 0, 1] },
            DetailSymbolFills = [new([[[0, 0, 0], [1, 0, 0], [0, 1, 0]]], -1, 0, 0, Masking: true)],
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [sheet, TitleBlock(51, sheet.Id, 50), TitleBlockType(50), view,
                Viewport(31, sheet.Id, view.Id, 100, 120), line, mask],
            FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>(),
            ViewDrawOrder = lineFirst is bool first
                ? new Dictionary<int, IReadOnlyList<int>> { [view.Id] = first ? [line.Id, mask.Id] : [mask.Id, line.Id] }
                : null,
        });

        string content = Assert.Single(SheetComposer.Render(document, sheet.Id).Pages).Content;

        int stroke = content.IndexOf("283.4646 340.1575 m 300.7446 348.7975 l S", StringComparison.Ordinal);
        int fill = content.IndexOf("283.4646 340.1575 m 292.1046 340.1575 l 283.4646 348.7975 l", StringComparison.Ordinal);
        Assert.True(stroke >= 0 && fill >= 0);
        Assert.Equal(maskOverLine, fill > stroke);
    }

    [Fact]
    public void Render_DraftingViewportWithOnlyADetailComponentKeepsItsTitle()
    {
        var sheet = Sheet(100, "S203", "Details");
        var view = View(30, "Masked", 0);
        view.Name = "Masked";
        view.NativeRootClassName = "DBViewLegend";
        view.ViewCrop = new(2, 3, 0, [1, 0, 0], [0, 1, 0], [0, 0, -1], 0, 0, 4, 3, false);
        var mask = new Element
        {
            Id = 41, SerializedOwnerDbViewId = view.Id, CategoryId = (int)BuiltInCategory.OST_DetailComponents,
            Transform = new() { Origin = [2, 3, 0], BasisX = [1, 0, 0], BasisY = [0, 1, 0], BasisZ = [0, 0, 1] },
            DetailSymbolFills = [new([[[0, 0, 0], [1, 0, 0], [0, 1, 0]]], -1, 0, 0, Masking: true)],
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [sheet, TitleBlock(51, sheet.Id, 50), TitleBlockType(50), view,
                Viewport(31, sheet.Id, view.Id, 100, 120), mask],
            FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>(),
        });

        var pdf = SheetComposer.Render(document, sheet.Id);

        if (pdf.Font is { } font)
        {
            string name = string.Concat("Masked".Select(c => font.GlyphOf(c).ToString("X4", CultureInfo.InvariantCulture)));
            Assert.Contains($"<{name}> Tj ET", Assert.Single(pdf.Pages).Content);
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void Render_DraftingViewportDrawsAnAnnotationSymbolWithItsLeader(bool filled, bool hidden)
    {
        var sheet = Sheet(100, "S300", "Details");
        var view = View(30, "Drafting", 0);
        view.NativeRootClassName = "DBViewAnonDrafting";
        view.ViewCrop = new(2, 3, 0, [1, 0, 0], [0, 1, 0], [0, 0, -1], 0, 0, 4, 3, true);
        // The symbol is drawn in paper feet; its transform carries the view scale of 1:100.
        var symbol = new Element
        {
            Id = 40, SerializedOwnerDbViewId = view.Id, CategoryId = (int)BuiltInCategory.OST_GenericAnnotation,
            AnnotationSymbol = new([100, 0, 0, 0, 100, 0, 0, 0, 100, 2, 3, 0],
                [new([[0, 0, 0], [0.01, 0, 0]], 70)],
                [new([3, 4, 0], [4, 4, 0], [4, 3, 0])], 0.005, 2 * Math.Atan(0.5), filled),
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [sheet, TitleBlock(51, sheet.Id, 50), TitleBlockType(50), view,
                Viewport(31, sheet.Id, view.Id, 100, 120), symbol],
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
            {
                [70] = ((int)BuiltInCategory.OST_GenericAnnotation, -1, 1, 1, 0, -3000010),
            },
            ViewHiddenCategories = hidden
                ? new Dictionary<int, HashSet<int>> { [view.Id] = [(int)BuiltInCategory.OST_GenericAnnotation] }
                : null,
        });

        string content = Assert.Single(SheetComposer.Render(document, sheet.Id).Pages).Content;

        const string curve = "283.4646 340.1575 m 292.1046 340.1575 l";
        const string leader = "292.1046 348.7975 m 300.7446 348.7975 l";
        const string solid = "292.1046 348.7975 m 296.4246 350.9575 l 296.4246 346.6375 l";
        const string open = "292.1046 348.7975 m 296.4246 350.9575 l S";
        Assert.Equal(!hidden, content.Contains(curve, StringComparison.Ordinal));
        Assert.Equal(!hidden, content.Contains(leader, StringComparison.Ordinal));
        Assert.Equal(!hidden && filled, content.Contains(solid, StringComparison.Ordinal));
        Assert.Equal(!hidden && !filled, content.Contains(open, StringComparison.Ordinal));
    }

    [SkippableFact]
    public void Read_DraftingAnnotationSymbolRetainsItsShownCurvesAndLeaders()
    {
        const string file = "rst_advanced_sample_project.rvt";
        string path = TestFiles.TryFindRelative(Path.Combine("2022", file)) ?? TestFiles.Find(file);
        var document = RvtDocument.Open(path);

        var symbol = document.GetElement(165042)!.AnnotationSymbol!;

        // A fillet weld on both sides: the two parts of the reference line and the two triangles. The tail, the
        // field flag and the all-around circle that the type hides are left out.
        Assert.Equal(8, symbol.Curves.Count);
        Assert.Equal(2, symbol.Leaders.Count);
        Assert.Equal(1.5, symbol.ArrowSize * 304.8, 6);
        Assert.Equal(30, symbol.ArrowAngle * 180 / Math.PI, 6);
        Assert.True(symbol.ArrowFilled);
        Assert.Equal(4, symbol.Transform[0], 9);
    }

    [SkippableFact]
    public void Read_TextNoteLeadersRetainTheArrowheadOfTheirType()
    {
        const string file = "rst_advanced_sample_project.rvt";
        string path = TestFiles.TryFindRelative(Path.Combine("2022", file)) ?? TestFiles.Find(file);
        var document = RvtDocument.Open(path);

        var filled = document.RawData.PlanNotes!.Values.SelectMany(view => view)
            .Where(note => note.Leaders.Count > 0 && note.ArrowSizeFeet > 0)
            .ToDictionary(note => note.ElementId, note => note.ArrowFilled);

        // One text type ends its leaders with an open arrow, the others with a filled one.
        Assert.False(filled[171632]);
        Assert.Equal(2, filled.Values.Count(value => value));
    }

    [SkippableFact]
    public void Read_LegendViewRetainsItsDetailDrawOrder()
    {
        const string file = "rme_advanced_sample_project.rvt";
        string path = TestFiles.TryFindRelative(Path.Combine("2022", file)) ?? TestFiles.Find(file);
        var document = RvtDocument.Open(path);

        var order = Assert.Contains(617787, document.RawData.ViewDrawOrder!);

        // The view's lines come first and its six break lines, which mask the ends of those lines, come last.
        Assert.Equal(58, order.Count);
        Assert.Equal(618043, order[0]);
        Assert.Equal([618108, 618109, 618110, 618111, 618112, 618113], order.TakeLast(6));
    }

    [SkippableTheory]
    [InlineData(false)]
    // A read that reports its progress decodes the geometry before the walk instead of beside it.
    [InlineData(true)]
    public void Read_LegendComponentsKeepTheirPlanSymbols(bool reportsProgress)
    {
        const string file = "rme_advanced_sample_project.rvt";
        string path = TestFiles.TryFindRelative(Path.Combine("2022", file)) ?? TestFiles.Find(file);
        var document = RvtDocument.Open(path,
            new RvtReaderOptions { Progress = reportsProgress ? new Progress<RvtReadProgress>() : null });

        var components = document.Elements.Where(element => element.OwnerViewId == 609068
            && element.RootClassName == "LegendComponent").OrderBy(element => element.Id).ToList();

        Assert.Equal([609109, 609149, 609184, 609220], components.Select(element => element.Id));
        // Three symbols are flat: four filled arrow heads each, with the lines of the diffuser and the arrow stems.
        foreach (var component in components.Where(element => element.Id != 609184))
        {
            Assert.Equal(4, component.DetailSymbolFills!.Count);
            Assert.NotEmpty(component.DetailSymbolLines!);
            Assert.NotNull(component.DetailSymbolPlacement);
        }
        Assert.Equal(6 + 4, components[0].DetailSymbolLines!.Count);
        // The sidewall diffuser is shown as a body, which is not projected.
        Assert.Null(components[2].DetailSymbolFills);
        Assert.Null(components[2].DetailSymbolLines);
    }

    [Theory]
    [InlineData(false, false, 100, true)]
    [InlineData(true, false, 100, false)]
    [InlineData(false, true, 100, false)]
    [InlineData(false, false, 50, false)]
    public void Render_LegendAnnotationUsesPaperScaleAndSavedVisibility(
        bool hideElement, bool hideCategory, int instanceScale, bool expected)
    {
        var sheet = Sheet(100, "S100", "Symbols");
        var view = View(30, "Legend", 0);
        view.NativeRootClassName = "DBViewLegend";
        view.ViewCrop = new(2, 3, 0, [1, 0, 0], [0, 1, 0], [0, 0, -1], 0, 0, 4, 4, false);
        var instance = new Element { Id = 33, SerializedOwnerDbViewId = view.Id,
            CategoryId = (int)BuiltInCategory.OST_GenericAnnotation, NativeRootClassName = "FamilyInstance" };
        var label = new TfBlockDeserializer.TitleBlockLabel(0, 0, 0, 0, 1, 1, 0, 0.03, 0.2,
            0, 0, 0, "", "");
        var document = Document(sheet, TitleBlockType(300), TitleBlock(301, sheet.Id, 300), view,
            Viewport(31, sheet.Id, view.Id, 100, 120), instance);
        document.RawData.LegendSymbols = new Dictionary<int, List<RevitFileInfo.LegendSymbol>>
        {
            [view.Id] =
            [
                new(instance.Id, [instanceScale, 0, 0, 0, instanceScale, 0, 0, 0, instanceScale, 2, 3, 0],
                    [new(0, 0, .125, 0, -1)], [], [(label, 10, "Sample")],
                    [new([(0, 0), (0.125, 0), (0, 0.125)], 255)]),
            ],
        };
        if (hideElement)
            document.RawData.ViewHiddenElements = new Dictionary<int, HashSet<int>> { [view.Id] = [instance.Id] };
        if (hideCategory)
            document.RawData.ViewHiddenCategories = new Dictionary<int, HashSet<int>>
                { [view.Id] = [instance.CategoryId!.Value] };

        var pdf = SheetComposer.Render(document, sheet.Id);
        string content = Assert.Single(pdf.Pages).Content;

        // The view origin is at the viewport anchor. An eighth of a paper foot is 108 points, at view scale 100.
        Assert.Equal(expected, content.Contains("283.4646 340.1575 m 391.4646 340.1575 l S", StringComparison.Ordinal));
        Assert.Equal(expected, content.Contains("1 0 0 rg", StringComparison.Ordinal));
        if (pdf.Font is { } font)
        {
            string sample = string.Concat("Sample".Select(c => font.GlyphOf(c).ToString("X4", CultureInfo.InvariantCulture)));
            Assert.Equal(expected, content.Contains($"<{sample}> Tj ET", StringComparison.Ordinal));
        }
    }

    [SkippableFact]
    public void Read_StructuralLegendRetainsThePlacedFamilyPreviewsAndSolidFill()
    {
        const string file = "rst_advanced_sample_project.rvt";
        string path = TestFiles.TryFindRelative(Path.Combine("2022", file)) ?? TestFiles.Find(file);
        var document = RvtDocument.Open(path);
        const int legendId = 159711;
        var symbols = Assert.Contains(legendId, document.RawData.LegendSymbols!);
        Assert.Collection(symbols.OrderBy(symbol => symbol.ElementId),
            span =>
            {
                Assert.Equal(159722, span.ElementId);
                Assert.Equal(12, span.Lines.Count);
                Assert.Equal(2, span.Fills.Count);
                Assert.All(span.Fills, fill =>
                {
                    Assert.Equal(0, fill.Color);
                    Assert.Equal(3, fill.Ring.Count);
                });
                double halfLength = 12.5 / FeetToMillimetres;
                Assert.Contains(span.Lines, line => line.X0 == 0 && line.Y0 == 0
                    && line.Y1 == 0 && Math.Abs(line.X1 - halfLength) < 1e-9);
                Assert.DoesNotContain(span.Fills, fill => fill.Ring.Any(point => Math.Abs(point.Y) > halfLength / 2));
            },
            tag =>
            {
                Assert.Equal(159726, tag.ElementId);
                Assert.Equal("1i", Assert.Single(tag.Labels).Sample);
            },
            grid =>
            {
                Assert.Equal(159730, grid.ElementId);
                Assert.Equal("0", Assert.Single(grid.Labels).Sample);
                Assert.Single(grid.Arcs);
            },
            spot =>
            {
                Assert.Equal(159734, spot.ElementId);
                Assert.Equal(4, spot.Lines.Count);
                var fill = Assert.Single(spot.Fills);
                Assert.Equal(0, fill.Color);
                Assert.Equal(3, fill.Ring.Count);
            },
            title =>
            {
                Assert.Equal(159740, title.ElementId);
                Assert.Equal(new[] { "1", "View Name", "View Scale" },
                    title.Labels.Select(label => label.Sample).Order(StringComparer.Ordinal));
                Assert.Equal(2, title.Arcs.Count);
            });
    }

    [SkippableTheory]
    [InlineData("none", true, false, false)]
    [InlineData("other-view", true, false, false)]
    [InlineData("hidden-element", true, false, false)]
    [InlineData("hidden-category", false, false, false)]
    [InlineData("unsupported", false, false, true)]
    [InlineData("saved", true, true, false)]
    [InlineData("saved", false, true, false)]
    [InlineData("alternate-below", false, true, false)]
    [InlineData("moved", false, true, false)]
    [InlineData("moved-without-leader", false, true, false)]
    [InlineData("opaque", false, true, false)]
    [InlineData("arrows", true, true, false)]
    // Arrows too long for their segment leave the dimension unprinted, and the grid chain stands in.
    [InlineData("short-arrows", true, false, true)]
    public void Render_UsesThePlacedPlansDimensions(string mode, bool cropped, bool nativeDimension, bool fallback)
    {
        const int dimensionCategory = (int)BuiltInCategory.OST_Dimensions;
        const int dimensionId = 600, styleId = 601;
        bool moved = mode is "moved" or "moved-without-leader" or "opaque";
        var sheet = Sheet(100, "E101", "Lighting");
        var level = Level(20, "Level 1");
        var view = View(30, "Level 1", level.Id);
        Add(view, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, 8);
        view.ViewCrop = new(0, 0, 0, [1, 0, 0], [0, 1, 0], [0, 0, -1], -3, -3, 12, 8, cropped);
        var list = new List<Element> { sheet, level, view, Viewport(31, sheet.Id, view.Id, 100, 120),
            Wall(32, level.Id, 0, 0, 3000, 0), Grid(40, 1), Grid(41, 9) };
        if (mode != "none")
            list.Add(new Element { Id = dimensionId, CategoryId = dimensionCategory,
                SerializedOwnerDbViewId = mode == "other-view" ? view.Id + 1 : view.Id });
        var length = new TfBlockDeserializer.UnitFormatOption("autodesk.spec.aec:length-2.0.1", "",
            "autodesk.unit.unit:millimeters-1.0.1", 1, 0, 0, 0, 0, 0, 0, 0);
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = list,
            ViewHiddenElements = mode == "hidden-element" ? new Dictionary<int, HashSet<int>> { [view.Id] = [dimensionId] } : null,
            ViewHiddenCategories = mode == "hidden-category"
                ? new Dictionary<int, HashSet<int>> { [view.Id] = [dimensionCategory] } : null,
            PlanDimensions = nativeDimension || mode is "hidden-element" or "hidden-category" or "short-arrows"
                ? new Dictionary<int, List<RevitFileInfo.PlanDimension>>
                {
                    [view.Id] =
                    [
                        new(dimensionId, styleId, [1, 4, 0], [1, 0, 0], [[1, 0, 0], [9, 0, 0]], [8])
                        {
                            Labels = moved ? new Dictionary<int, RevitFileInfo.PlanDimensionLabel> { [0] = new(3.5, -3, "Clear") } : null,
                            WitnessGaps = moved ? new Dictionary<int, double> { [0] = 0.02 } : null,
                            LeaderEnabled = mode == "moved",
                        },
                    ],
                } : null,
            PlanDimensionStyles = new Dictionary<int, RevitFileInfo.PlanDimensionStyle>
            {
                [styleId] = new(0.01, 60, 61, 0, 0.01, 0.01, 0.01, mode == "short-arrows" ? 0.03 : 0.01)
                {
                    ArrowAngle = mode is "arrows" or "short-arrows" ? 0.5 : 0,
                    CurvedLeaderForMovedText = true,
                    OpaqueText = mode == "opaque",
                    AlternateFormatBelow = mode == "alternate-below"
                        ? new("", "", "autodesk.unit.unit:feetFractionalInches-1.0.0", 1d / 12, 0, 0, 0, 0, 0, 0, 0)
                        : null,
                },
            },
            SerializedFormatSettings = new Compact.CompactFormatSettings(new([length], 1, 0, 1, 1),
                UnitSchemaEvaluator.EvaluateDisplay(new(0, 0, []), out _)!, new Dictionary<string, Compact.CompactSymbolLabel>
                {
                    ["autodesk.unit.symbol:footSingleQuote-1.0.1"] = new("'", false, false),
                    ["autodesk.unit.symbol:inchDoubleQuote-1.0.1"] = new("\"", false, false),
                }),
        });

        var pdf = SheetComposer.Render(document, sheet.Id);
        if (fallback && pdf.Font == null) throw new SkipException("No TrueType font was found on this machine.");
        var content = Assert.Single(pdf.Pages).Content;
        Assert.Equal(nativeDimension, content.Contains("292.1046 374.7175 m 361.2246 374.7175 l S", StringComparison.Ordinal));
        Assert.Equal(fallback, content.Contains("0.4252 w\n0.3 G\n", StringComparison.Ordinal));
        if (mode == "alternate-below")
        {
            var font = pdf.Font ?? throw new SkipException("No TrueType font was found on this machine.");
            string Encoded(string value) => string.Concat(value.Select(c => font.GlyphOf(c).ToString("X4", CultureInfo.InvariantCulture)));
            Assert.Contains($"<{Encoded("2438")}> Tj", content);
            Assert.Contains($"<{Encoded("8' - 0\"")}> Tj", content);
        }
        if (moved)
        {
            var font = pdf.Font ?? throw new SkipException("No TrueType font was found on this machine.");
            string below = string.Concat("Clear".Select(c => font.GlyphOf(c).ToString("X4", CultureInfo.InvariantCulture)));
            Assert.Contains($"<{below}> Tj", content);
            Assert.Contains("292.1046 374.7175 m 292.1046 357.4375 l S", content);
            Assert.Contains("292.1046 374.7175 m 292.1046 383.3575 l S", content);
            Assert.Equal(mode == "moved", content.Contains("326.6646 374.7175 m ", StringComparison.Ordinal));
            // An opaque type paints a white box under the value and under the text below it.
            Assert.Equal(mode == "opaque" ? 2 : 0,
                System.Text.RegularExpressions.Regex.Matches(content, @"1 1 1 rg\n(\S+ \S+ [ml] ){4}h f\n").Count);
            // The label is set in a whole number of half points.
            var size = System.Text.RegularExpressions.Regex.Match(content, $@"(\S+) Tf [^\n]*<{below}> Tj");
            Assert.True(size.Success);
            Assert.Equal(0, double.Parse(size.Groups[1].Value, CultureInfo.InvariantCulture) % 0.5);
        }

        static Element Grid(int id, double x) => new()
        {
            Id = id, CategoryId = (int)BuiltInCategory.OST_Grids,
            Location = new LocationCurve { CurveType = "Line", StartPoint = [x, -5, 0], EndPoint = [x, 10, 0] },
        };
    }

    [Fact]
    public void Render_CoarseMechanicalPlanUsesTheStoredRouteWithinItsCropAndRange()
    {
        var sheet = Sheet(100, "M101", "Mechanical");
        var level = Level(20, "Level 1");
        var view = View(30, "Level 1", level.Id);
        Add(view, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, 4);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, 1);
        view.ViewCrop = new(0, 0, 0, [1, 0, 0], [0, 1, 0], [0, 0, -1], 0, 0, 10, 10, true);
        var route = Duct(40, 2, 8);
        var hidden = Duct(41, 3, 8);
        var overhead = Duct(42, 4, 11);
        const int ductCategory = (int)BuiltInCategory.OST_DuctCurves;
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [sheet, level, view, Viewport(31, sheet.Id, view.Id, 100, 120),
                Wall(32, level.Id, 0, 0, 5000, 0), route, hidden, overhead,
                TitleBlock(51, sheet.Id, 50), TitleBlockType(50)],
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [view.Id] = ([4, 10, 0], [level.Id, level.Id, level.Id]) },
            ViewHiddenElements = new Dictionary<int, HashSet<int>> { [view.Id] = [hidden.Id] },
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)> { [70] = (ductCategory, -1, 1, 1, 255, -1) },
            PenWidthTable = (new Dictionary<int, double[]> { [100] = [1d / 864] }, []),
        });

        string pdf = Assert.Single(SheetComposer.Render(document, sheet.Id).Pages).Content;
        Assert.Contains("1 0 0 RG\n283.4646 357.4375 m 369.8646 357.4375 l S", pdf);
        Assert.DoesNotContain("1 0 0 RG\n283.4646 366.0775 m", pdf);
        Assert.DoesNotContain("1 0 0 RG\n283.4646 374.7175 m", pdf);

        static Element Duct(int id, double y, double z)
        {
            var duct = new Element { Id = id, CategoryId = ductCategory, BoundingBox = [-5, y, z, 15, y, z] };
            var fields = new TfBlockDeserializer.NativeParams();
            for (int i = 0; i < 3; i++)
            {
                fields.DoubleFields["87:m_pCrv.origin@" + i] = i == 0 ? -5 : i == 1 ? y : z;
                fields.DoubleFields["87:m_pCrv.dirVec@" + i] = i == 0 ? 1 : 0;
            }
            fields.DoubleFields["87:m_pCrv.endParams@0"] = 0;
            fields.DoubleFields["87:m_pCrv.endParams@1"] = 20;
            ElementBuilder.ApplyMepCurveGeometry(fields, 3148, (_, _, _, _) => { }, duct);
            return duct;
        }
    }

    [Theory]
    [InlineData(true, 0, "0.502")]
    [InlineData(true, 50, "0.751")]
    [InlineData(false, 0, "0.502")]
    public void Render_ShadedMechanicalFloorProjectsItsSavedModelGrids(bool showPatterns, int brightness, string color)
    {
        var sheet = Sheet(100, "M101", "Mechanical");
        var level = Level(20, "Level 1");
        var view = View(30, "Level 1", level.Id);
        Add(view, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, 4);
        Add(view, BuiltInParameter.VIEW_DETAIL_LEVEL, StorageType.Integer, 1);
        view.ViewCrop = new(0, 0, 0, [1, 0, 0], [0, 1, 0], [0, 0, -1], 0, 0, 10, 10, true);
        var floor = new Element { Id = 40, CategoryId = (int)BuiltInCategory.OST_Floors, Geometry = new() };
        floor.Geometry.Faces.Add(new GeoFace
        {
            PlaneSurface = true, Normal = [0, 0, 1], ModelPattern = new(55, [0.25, 0.75, 1], [1, 0, 0], [0, 1, 0], 0x808080),
            OuterVertices = [[1, 1, 1], [9, 1, 1], [9, 9, 1], [1, 9, 1]],
            InnerVertices = [[[3, 3, 1], [3, 5, 1], [5, 5, 1], [5, 3, 1]]],
        });
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [sheet, level, view, Viewport(31, sheet.Id, view.Id, 100, 120),
                Wall(32, level.Id, 0, 0, 5000, 0), floor, TitleBlock(51, sheet.Id, 50), TitleBlockType(50)],
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [view.Id] = ([4, 10, 0], [level.Id, level.Id, level.Id]) },
            ShadedPlansWithSurfacePatterns = showPatterns ? new HashSet<int> { view.Id } : null,
            HalftoneUnderlay = (brightness, -1),
            FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
            {
                [55] = ("Tile", [new(0, 0, 0, 0, 2, [], 1, 0), new(Math.PI / 2, 0, 0, 0, 2, [], 1, 0)]),
            },
        });

        string pdf = Assert.Single(SheetComposer.Render(document, sheet.Id).Pages).Content;
        Assert.Equal(showPatterns, pdf.Contains($"{color} {color} {color} RG", StringComparison.Ordinal));
        if (showPatterns)
        {
            Assert.Contains("W* n", pdf);
            Assert.Contains("283.4646 346.6375 m 369.8646 346.6375 l S", pdf);
            Assert.Contains("285.6246 340.1575", pdf);
        }
    }

    [Theory]
    [InlineData(true, false, false, true)]
    [InlineData(false, false, false, false)]
    [InlineData(true, true, false, false)]
    [InlineData(true, false, true, false)]
    public void Render_ArchitecturalHiddenLineFloorPrintsSolidAndDashedSurfaceGrids(
        bool showPatterns, bool hideFloor, bool hideSurfaceCategory, bool printed)
    {
        var sheet = Sheet(100, "A101", "Architecture");
        var level = Level(20, "Level 1");
        var view = View(30, "Level 1", level.Id);
        Add(view, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, 1);
        view.ViewCrop = new(0, 0, 0, [1, 0, 0], [0, 1, 0], [0, 0, -1], 0, 0, 10, 10, true);
        var floor = new Element { Id = 40, CategoryId = (int)BuiltInCategory.OST_Floors, Geometry = new() };
        floor.Geometry.Faces.Add(new GeoFace
        {
            PlaneSurface = true, Normal = [0, 0, 1], ModelPattern = new(55, [0.25, 0.75, 0], [1, 0, 0], [0, 1, 0], 0xFF),
            OuterVertices = [[1, 1, 0], [9, 1, 0], [9, 9, 0], [1, 9, 0]],
        });
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [sheet, level, view, Viewport(31, sheet.Id, view.Id, 100, 120),
                Wall(32, level.Id, 0, 0, 5000, 0), floor, TitleBlock(51, sheet.Id, 50), TitleBlockType(50)],
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [view.Id] = ([4, 10, 0], [level.Id, level.Id, level.Id]) },
            UnshadedHiddenLineViews = new HashSet<int> { view.Id },
            OpaqueViewsWithSurfacePatterns = showPatterns ? new HashSet<int> { view.Id } : null,
            ViewHiddenElements = hideFloor ? new Dictionary<int, HashSet<int>> { [view.Id] = [floor.Id] } : null,
            ViewHiddenCategories = hideSurfaceCategory
                ? new Dictionary<int, HashSet<int>> { [view.Id] = [(int)BuiltInCategory.OST_FloorsSurfacePattern] } : null,
            HalftoneUnderlay = (50, -1),
            FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
            {
                [55] = ("Model pattern", [new(0, 0, 0, 0, 2, [], 1, 0),
                    new(Math.PI / 2, 0, 0, 0.5, 2, [0.25, 0.75], 1, 0)]),
            },
        });

        string pdf = Assert.Single(SheetComposer.Render(document, sheet.Id).Pages).Content;
        var strokes = System.Text.RegularExpressions.Regex.Matches(pdf,
            @"1 0 0 RG\n([\d.-]+) ([\d.-]+) m ([\d.-]+) ([\d.-]+) l S");
        if (!printed) Assert.Empty(strokes);
        else
        {
            Assert.Contains(strokes, stroke => stroke.Groups[2].Value == stroke.Groups[4].Value);
            Assert.Contains(strokes, stroke => stroke.Groups[1].Value == stroke.Groups[3].Value);
        }
    }

    [Fact]
    public void Render_SheetOwnedLinesUsePaperCoordinatesAndTheModelPenOfTheFinestScale()
    {
        var sheet = Sheet(100, "M100", "Legends");
        var line = new Element
        {
            Id = 40, SerializedOwnerDbViewId = sheet.Id, NativeRootClassName = "CurveElem",
            CategoryId = (int)BuiltInCategory.OST_Lines,
            Location = new() { StartPoint = [0.25, 0.5, 0], EndPoint = [0.75, 0.5, 0] },
        };
        Add(line, BuiltInParameter.BUILDING_CURVE_GSTYLE, StorageType.ElementId, 70);
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [sheet, TitleBlock(51, sheet.Id, 50), TitleBlockType(50), line],
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)> { [70] = (71, -1, 1, 1, 255, -3000010) },
            // The sheet has no view scale: the line prints with the pen row nearest to 1:1 (here 1:10), not the annotation
            // pen (0.25) and not the coarser rows, and with round caps.
            PenWidthTable = (new Dictionary<int, double[]> { [10] = [2 / 864.0], [100] = [0.5 / 864] }, [0.25 / 864.0]),
        });

        var page = Assert.Single(SheetComposer.Render(document, sheet.Id).Pages);
        Assert.Contains("1 J\n2 w\n0 G\n1 0 0 RG\n216 432 m 648 432 l S", page.Content);
    }

    [Fact]
    public void Render_UnplacedDetailGroupSheetCentersItsContentsOnCustomPaper()
    {
        var sheet = Sheet(100, "D102", "Detail group");
        sheet.NativeRootClassName = "DBViewDrafting";
        sheet.SerializedUnplacedOwnerId = 101;
        var groupType = new Element
        {
            Id = 101, NativeRootClassName = "ElementGroupType", CategoryId = (int)BuiltInCategory.OST_IOSDetailGroups,
        };
        var group = new Element
        {
            Id = 102, NativeRootClassName = "ElementGroup", TypeId = groupType.Id, SerializedOwnerDbViewId = sheet.Id,
            BoundingBox = [2, 3, 0, 2 + 30 / FeetToMillimetres, 3 + 20 / FeetToMillimetres, 0],
        };
        var line = new Element
        {
            Id = 103, SerializedOwnerDbViewId = sheet.Id, NativeRootClassName = "CurveElem",
            CategoryId = (int)BuiltInCategory.OST_Lines,
            Location = new() { StartPoint = [2, 3, 0], EndPoint = [2 + 30 / FeetToMillimetres, 3, 0] },
        };
        Add(line, BuiltInParameter.BUILDING_CURVE_GSTYLE, StorageType.ElementId, 70);
        var ordinary = Sheet(200, "D103", "No decoded title block");
        ordinary.NativeRootClassName = "DBViewDrafting";
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [sheet, groupType, group, line, ordinary],
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)> { [70] = (71, -1, 1, 1, 0, -3000010) },
            PenWidthTable = (new Dictionary<int, double[]> { [10] = [1.8 / 864] }, [0.5 / 864]),
        });

        var pdf = SheetComposer.RenderSheets(document, [sheet.Id, ordinary.Id]);
        var page = pdf.Pages[0];
        Assert.Equal(103.2, page.Size.InPoints.Width, 4);
        Assert.Equal(72, page.Size.InPoints.Height, 4);
        Assert.Equal(page.Size, SheetComposer.Sheets(document)[0].Page);
        Assert.Equal("D102 - Detail group", page.OutlineTitle);
        Assert.Contains("1 J\n1.8 w", page.Content);
        Assert.Contains("9.0803 7.6535 m 94.1197 7.6535 l S", page.Content);
        Assert.DoesNotContain(" re ", page.Content);
        Assert.DoesNotContain("BT", page.Content);
        Assert.Equal(PdfPageSize.A1.Landscape, pdf.Pages[1].Size);
    }

    [SkippableFact]
    public void Render_SectionNoteProjectsSavedLeaderOutsideTheModelCrop()
    {
        if (PdfFonts.TryFind(out _) is not { } font) throw new SkipException("A PDF font is required.");
        var view = View(30, "Section", 0);
        view.NativeRootClassName = "DBViewSection";
        view.ViewHorizontalDirection = [0, -1, 0];
        view.ViewVerticalDirection = [0, 0, 1];
        view.ViewAnnotationCropActive = true;
        view.ViewAnnotationCrop = (0, 2 / FeetToMillimetres, 0, 0);
        var crop = new ViewCropFrame(0, 0, 0, [0, -1, 0], [0, 0, 1], [1, 0, 0], 0, 0, 3, 6, true);
        var note = new RevitFileInfo.PlanNote("Note", 10, 0, -4, 0.01, 0.01, false, false, false, 0, 71,
            false, [new([0, -2, 2], [0, -3, 3], [0, -4, 3])], 0, 0, 100)
            { SpatialLayout = new([0, -4, 5], [0, -1, 0], [0, 0, 1], false) };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [view],
            PlanNotes = new Dictionary<int, List<RevitFileInfo.PlanNote>> { [view.Id] = [note] },
        });
        var page = new PdfDocument { Font = font }.AddPage(PdfPageSize.A4);
        PlanPrinter.DrawSectionNotes(page, document, view, FeetToMillimetres, 0, 0, 0, 0, crop);

        Assert.Contains("0 0 14.1732 17.0079 re W n", page.Content);
        Assert.Contains("5.6693 5.6693 m 8.5039 8.5039 l S", page.Content);
        Assert.Contains("8.5039 8.5039 m 11.3386 8.5039 l S", page.Content);
        Assert.Contains("BT", page.Content);
        Assert.EndsWith("Q\n", page.Content);
    }

    [SkippableTheory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Render_SectionNoteOfRegularArialFollowsTheSystemLayout(bool rightAligned, bool regularArial)
    {
        const double fontPoints = 20;
        const double millimetresPerPoint = 25.4 / 72;
        double size = fontPoints * millimetresPerPoint;
        if (PdfFonts.TryFind(out _) is not { } font
            || !string.Equals(font.Name, "Arial", StringComparison.OrdinalIgnoreCase)
            || !WindowsArialLayout.TryMeasureAtSize(" ", size, out _, out double arialAscent))
            throw new SkipException("Windows Arial metrics are required.");

        var view = View(30, "Section", 0);
        view.NativeRootClassName = "DBViewSection";
        view.ViewHorizontalDirection = [1, 0, 0];
        view.ViewVerticalDirection = [0, 0, 1];
        var note = new RevitFileInfo.PlanNote("First line\nSecond", fontPoints, 0, 0, 1, 0.2, false, false, false, 0, 71,
            false, [], 0, 0, 100)
            { SpatialLayout = new([5 / FeetToMillimetres, 0, 5 / FeetToMillimetres], [1, 0, 0], [0, 0, 1], rightAligned, regularArial) };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [view],
            PlanNotes = new Dictionary<int, List<RevitFileInfo.PlanNote>> { [view.Id] = [note] },
        });
        var page = new PdfDocument { Font = font }.AddPage(PdfPageSize.A4);
        PlanPrinter.DrawSectionNotes(page, document, view, 1, 0, 0, 0, 0);

        string[] lines = note.Text.Split('\n');
        double ascent = regularArial ? arialAscent : size * font.Ascent / font.UnitsPerEm;
        double pitch = note.HeightFeet * FeetToMillimetres / lines.Length;
        var placed = System.Text.RegularExpressions.Regex.Matches(page.Content, @" 1 0 -?0 1 (\S+) (\S+) Tm ")
            .Select(match => (X: double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture),
                Y: double.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture))).ToList();
        Assert.Equal(lines.Length, placed.Count);
        for (int i = 0; i < lines.Length; i++)
        {
            // Revit sets a right-aligned line by its width in the system layout, not by the glyph advances.
            double width = !rightAligned ? 0
                : regularArial && WindowsArialLayout.TryMeasureAtSize(lines[i], size, out double systemWidth, out _)
                    ? systemWidth : page.MeasureText(lines[i], size);
            Assert.Equal((5 - width) / millimetresPerPoint, placed[i].X, 3);
            Assert.Equal((5 - ascent - pitch * i) / millimetresPerPoint, placed[i].Y, 3);
        }
        if (rightAligned && regularArial)
            Assert.True(WindowsArialLayout.TryMeasureAtSize(lines[0], size, out double layoutWidth, out _)
                && Math.Abs(layoutWidth - page.MeasureText(lines[0], size)) > 0.01,
                "The system layout is expected to differ from the glyph advances.");
    }

    [SkippableTheory]
    [InlineData(@"\pard\qc\cf1\fs24 www.autodesk.com/revit\par", true)]
    [InlineData(@"\pard\qc\cf1\fs24\b0 www.autodesk.com/revit\par", true)]
    [InlineData(@"\pard\qc\cf1\b\fs24 www.autodesk.com/revit\par", false)]
    [InlineData(@"\pard\qc\cf1\i\fs24 www.autodesk.com/revit\par", false)]
    public void Render_CentresATitleBlockTextOfRegularArialByItsSystemLayoutWidth(string paragraph, bool regularArial)
    {
        const double millimetresPerPoint = 25.4 / 72;
        const double size = 12 * millimetresPerPoint;
        const string text = "www.autodesk.com/revit";
        if (PdfFonts.TryFind(out _) is not { } font
            || !string.Equals(font.Name, "Arial", StringComparison.OrdinalIgnoreCase)
            || !WindowsArialLayout.TryMeasureAtSize(text, size, out double layoutWidth, out _))
            throw new SkipException("Windows Arial metrics are required.");

        var sheet = Sheet(100, "A101", "Plans");
        var document = Document(sheet, TitleBlockType(300), TitleBlock(301, sheet.Id, 300));
        document.RawData.TitleBlockLines = new Dictionary<int, IReadOnlyList<(double, double, double, double, int)>>
            { [300] = [(0, 0, 1, 0, 0)] };
        byte[] rtf = System.Text.Encoding.Latin1.GetBytes(
            @"{\rtf1\ansi\ansicpg1252\deff0{\fonttbl{\f0\fnil\fcharset0 Arial;}}{\colortbl ;\red0\green0\blue0;}" + paragraph + "}");
        document.RawData.TitleBlockTexts = new Dictionary<int, IReadOnlyList<TfBlockDeserializer.TitleBlockText>>
            { [300] = [new(100 / FeetToMillimetres, 50 / FeetToMillimetres, 0, 0, 1, 1, 0, 0.05, 0.3, 1, 0x2281, rtf)] };

        var page = Assert.Single(SheetComposer.Render(document, sheet.Id).Pages);

        // Revit centres the text by its width in the system layout, not by the glyph advances.
        double glyphWidth = page.MeasureText(text, size);
        Assert.True(Math.Abs(layoutWidth - glyphWidth) > 0.5, "The system layout is expected to differ from the glyph advances.");
        double left = regularArial
            ? 100 - layoutWidth / 2 - WindowsArialLayout.HalfPixelMillimetres
            : 100 - glyphWidth / 2;
        // An italic text takes a face of its own, which is placed with a text matrix.
        var match = Assert.Single(System.Text.RegularExpressions.Regex.Matches(page.Content,
            @"BT /F\d+ [\d.]+ Tf (?:\S+ \S+ \S+ \S+ )?(\S+) (\S+) T[dm] <"));
        Assert.InRange(Math.Abs(left / millimetresPerPoint - double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)),
            0, 0.001);
    }

    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void Render_TextNoteLeaderEndsWithTheArrowheadOfItsStyle(bool filled)
    {
        if (PdfFonts.TryFind(out _) is not { } font) throw new SkipException("A PDF font is required.");
        var page = new PdfDocument { Font = font }.AddPage(PdfPageSize.A4);
        static double Feet(double millimetres) => millimetres / FeetToMillimetres;
        var note = new RevitFileInfo.PlanNote("Note", 10, Feet(30), Feet(20), 0.05, 0.01, false, false, false, 0, 71,
            false, [new([Feet(10), Feet(10), 0], [Feet(20), Feet(10), 0], [Feet(30), Feet(20), 0])],
            Feet(3), 2 * Math.Atan(0.5), 100)
            { ArrowFilled = filled };

        Assert.True(PlanPrinter.DrawTextNote(page, RvtDocument.FromInfo(new RevitFileInfo()), note,
            feet => feet * FeetToMillimetres, feet => feet * FeetToMillimetres));

        // The tip is at 10 mm, 10 mm. A filled head is 3 mm along the leader and 1.5 mm to each side of it.
        const string triangle = "28.3465 28.3465 m 36.8504 32.5984 l 36.8504 24.0945 l h B";
        if (filled) Assert.Contains(triangle, page.Content);
        else
        {
            Assert.DoesNotContain(triangle, page.Content);
            Assert.Contains("28.3465 28.3465 m 35.9526 24.5434 l S", page.Content);
            Assert.Contains("28.3465 28.3465 m 35.9526 32.1495 l S", page.Content);
        }
    }

    [SkippableTheory]
    [InlineData(0, 0, 0)]
    [InlineData(0.5, 0.5, 0.5)]
    [InlineData(1, 1, 1)]
    [InlineData(1, 1, 0)]
    public void Render_AnchoredNoteSitsOnItsPoint(double side, double level, double alignment)
    {
        if (PdfFonts.TryFind(out _) is not { } font) throw new SkipException("A PDF font is required.");
        var page = new PdfDocument { Font = font }.AddPage(PdfPageSize.A4);
        static double Feet(double millimetres) => millimetres / FeetToMillimetres;
        // A box 60 mm wide and 10 mm tall on the point 100 mm, 100 mm.
        var note = new RevitFileInfo.PlanNote("Note", 10, Feet(100), Feet(100), Feet(60), Feet(10), false, false, false,
            0, 71, false, [], 0, 0, 100) { Anchor = new(side, level, alignment) };

        Assert.True(PlanPrinter.DrawTextNote(page, RvtDocument.FromInfo(new RevitFileInfo()), note,
            feet => feet * FeetToMillimetres, feet => feet * FeetToMillimetres));

        const double size = 10 * 25.4 / 72;
        double x = 100 - side * 60 + alignment * (60 - page.MeasureText("Note", size));
        double baseline = 100 + level * 10 - size * font.Ascent / font.UnitsPerEm;
        string[] text = Assert.Single(page.Content.Split('\n'), line => line.Contains(" Td ", StringComparison.Ordinal))
            .Split(' ');
        int move = Array.IndexOf(text, "Td");
        Assert.Equal(x * 72 / 25.4, double.Parse(text[move - 2], CultureInfo.InvariantCulture), 2);
        Assert.Equal(baseline * 72 / 25.4, double.Parse(text[move - 1], CultureInfo.InvariantCulture), 2);
    }

    [SkippableTheory]
    [InlineData("nothing", true)]
    [InlineData("element", false)]
    [InlineData("text notes", false)]
    [InlineData("note style category", false)]
    public void Render_PlanNotesLeaveOutWhatTheViewHides(string hidden, bool printed)
    {
        if (PdfFonts.TryFind(out _) is not { } font) throw new SkipException("A PDF font is required.");
        var page = new PdfDocument { Font = font }.AddPage(PdfPageSize.A4);
        const int viewId = 5, noteId = 100, styleCategory = 71;
        var info = new RevitFileInfo
        {
            PlanNotes = new Dictionary<int, List<RevitFileInfo.PlanNote>>
            {
                [viewId] = [new("Note", 10, 0.5, 0.5, 0.2, 0.05, false, false, false, 0, styleCategory, false, [], 0, 0,
                    noteId) { Anchor = new(0, 0, 0) }],
            },
        };
        if (hidden == "element") info.ViewHiddenElements = new Dictionary<int, HashSet<int>> { [viewId] = [noteId] };
        else if (hidden != "nothing")
            info.ViewHiddenCategories = new Dictionary<int, HashSet<int>>
            {
                [viewId] = [hidden == "text notes" ? (int)BuiltInCategory.OST_TextNotes : styleCategory],
            };
        var crop = new ViewCropFrame(0, 0, 0, [1, 0, 0], [0, 1, 0], [0, 0, 1], 0, 0, 1, 1, true);
        var content = new PlanPrinter.PlanContent([], [], [], [], [], [], [], [], [], [], [], 0, 0, 304.8, 304.8);

        PlanPrinter.DrawPlanNotes(page, RvtDocument.FromInfo(info), viewId, crop, content, 10, 0, 0);

        Assert.Equal(printed, page.Content.Contains(" Tj", StringComparison.Ordinal));
    }

    [SkippableTheory]
    [InlineData("nothing", false)]
    // A type with an opaque text background hides what is under each line of its text.
    [InlineData("nothing", true)]
    [InlineData("element", false)]
    [InlineData("category", false)]
    public void Render_SpotCoordinateDrawsItsSymbolLeaderAndBothValues(string hidden, bool opaque)
    {
        if (PdfFonts.TryFind(out _) is not { } font) throw new SkipException("A PDF font is required.");
        var page = new PdfDocument { Font = font }.AddPage(PdfPageSize.A4);
        const int viewId = 5, spotId = 100, lineStyle = 72, solid = 80;
        const int category = (int)BuiltInCategory.OST_SpotCoordinates;
        // A symbol with one 0.04 ft arm along its x axis and a filled corner below it; the text 2.4 mm tall.
        var style = new RevitFileInfo.SpotCoordinateStyle(0.008, 0.005, 0.02, "N", "E", opaque, false, 60, 0.005, 0.35,
            [new([[0, 0, 0], [0.04, 0, 0]], lineStyle)],
            [new([[[0, 0, 0], [0, -0.006, 0], [0.006, 0, 0]]], solid, lineStyle, 0)]);
        var length = new TfBlockDeserializer.UnitFormatOption("autodesk.spec.aec:length-2.0.1", "",
            "autodesk.unit.unit:millimeters-1.0.1", 1, 0, 0, 0, 0, 0, 0, 0);
        var info = new RevitFileInfo
        {
            // The reader gives a spot coordinate the category of spot elevations.
            Elements = [new Element { Id = spotId, CategoryId = (int)BuiltInCategory.OST_SpotElevations }],
            // At 1:100 the point stands at 3.048 mm, the bend at 6.096 mm and the shoulder ends at x 15.24 mm.
            SpotCoordinates = new Dictionary<int, List<RevitFileInfo.SpotCoordinate>>
            {
                [viewId] = [new(spotId, [1, 1, 0], [2, 2, 0], 3, 1250 / 304.8, 31500 / 304.8, style)],
            },
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
                { [lineStyle] = (61, -1, 1, 1, 0, -3000010) },
            FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
                { [solid] = ("Solid fill", []) },
            SerializedFormatSettings = new Compact.CompactFormatSettings(new([length], 1, 0, 1, 1),
                UnitSchemaEvaluator.EvaluateDisplay(new(0, 0, []), out _)!, new Dictionary<string, Compact.CompactSymbolLabel>()),
        };
        if (hidden == "element") info.ViewHiddenElements = new Dictionary<int, HashSet<int>> { [viewId] = [spotId] };
        if (hidden == "category") info.ViewHiddenCategories = new Dictionary<int, HashSet<int>> { [viewId] = [category] };
        var crop = new ViewCropFrame(0, 0, 0, [1, 0, 0], [0, 1, 0], [0, 0, 1], 0, 0, 1, 1, true);
        var content = new PlanPrinter.PlanContent([], [], [], [], [], [], [], [], [], [], [], 0, 0, 304.8, 304.8);

        PlanPrinter.DrawSpotCoordinates(page, RvtDocument.FromInfo(info), viewId, crop, content, 100, 0, 0);

        if (hidden != "nothing")
        {
            Assert.DoesNotContain(" Tj", page.Content);
            Assert.DoesNotContain(" l S", page.Content);
            return;
        }
        // The symbol is turned so that its arm runs back from the end of the shoulder.
        Assert.Contains("43.2 17.28 m 8.64 17.28 l S", page.Content);
        Assert.Contains("43.2 17.28 m 43.2 12.096 l 38.016 17.28 l h f*", page.Content);
        Assert.Contains("8.64 8.64 m 17.28 17.28 l S", page.Content);
        Assert.Contains("17.28 17.28 m 43.2 17.28 l S", page.Content);
        string Encoded(string value) => string.Concat(value.Select(c => font.GlyphOf(c).ToString("X4", CultureInfo.InvariantCulture)));
        double[] Position(string text)
        {
            string line = Assert.Single(page.Content.Split('\n'), line => line.Contains($"<{Encoded(text)}> Tj", StringComparison.Ordinal));
            string[] parts = line.Split(' ');
            int move = Array.IndexOf(parts, "Td");
            return [double.Parse(parts[move - 2], CultureInfo.InvariantCulture) * 25.4 / 72,
                double.Parse(parts[move - 1], CultureInfo.InvariantCulture) * 25.4 / 72];
        }
        double size = SheetComposer.SymbolLabelTextSize(font, 0, 0.008);
        double widest = Math.Max(page.MeasureText("N 1250", size), page.MeasureText("E 31500", size));
        double pitch = size * (font.Ascent - font.Descent + Math.Max(0, font.LineGap)) / font.UnitsPerEm;
        double below = -size * font.Descent / font.UnitsPerEm;
        var north = Position("N 1250");
        var east = Position("E 31500");
        // One block left aligned, its middle 0.02 ft back from the end of the shoulder and its bottom 0.005 ft above it.
        Assert.Equal(15.24 - 0.02 * 304.8 - widest / 2, north[0], 3);
        Assert.Equal(north[0], east[0], 3);
        Assert.Equal(6.096 + 0.005 * 304.8 + below, east[1], 3);
        Assert.Equal(east[1] + pitch, north[1], 3);

        // Each white mask spans its own line, from the descent below its baseline to the ascent above it, before the text.
        double ascent = size * font.Ascent / font.UnitsPerEm;
        var masks = new List<(double Left, double Bottom, double Right, double Top)>();
        string fill = "";
        foreach (string line in page.Content.Split('\n'))
        {
            if (line.EndsWith(" rg", StringComparison.Ordinal)) fill = line;
            if (fill != "1 1 1 rg" || !line.EndsWith(" h f", StringComparison.Ordinal)) continue;
            Assert.DoesNotContain(" Tj", page.Content[..page.Content.IndexOf(line, StringComparison.Ordinal)]);
            var numbers = line.Split(' ').Where(part => part is not ("m" or "l" or "h" or "f"))
                .Select(part => double.Parse(part, CultureInfo.InvariantCulture) * 25.4 / 72).ToArray();
            var xs = numbers.Where((_, i) => i % 2 == 0).ToArray();
            var ys = numbers.Where((_, i) => i % 2 == 1).ToArray();
            masks.Add((xs.Min(), ys.Min(), xs.Max(), ys.Max()));
        }
        if (!opaque)
        {
            Assert.Empty(masks);
            return;
        }
        Assert.Equal(2, masks.Count);
        foreach (var (position, text) in new[] { (north, "N 1250"), (east, "E 31500") })
        {
            var mask = Assert.Single(masks, mask => Math.Abs(mask.Bottom - (position[1] - below)) < 1e-3);
            Assert.Equal(position[0], mask.Left, 3);
            Assert.Equal(position[0] + page.MeasureText(text, size), mask.Right, 3);
            Assert.Equal(position[1] + ascent, mask.Top, 3);
        }
    }

    /// <summary>Sheet S101 of the structural sample saved by a later release, read in the Revit 2022 layout, prints the spot
    /// coordinate of its Level 2 plan with the values the Revit 2022 file prints: the values are formatted by the file's own
    /// units element, as for that file.</summary>
    [SkippableTheory]
    [InlineData("2024")]
    [InlineData("2026")]
    public void Render_SpotCoordinateOfALaterReleasePrintsItsFormattedValues(string release)
    {
        var document = RvtDocument.Open(TestFiles.FindRelative(Path.Combine(release, "rstbasicsampleproject.rvt")),
            new RvtReaderOptions { R22Layout = true });
        var sheet = Assert.Single(SheetComposer.Sheets(document), sheet => sheet.Number == "S101");
        var page = Assert.Single(SheetComposer.RenderSheets(document, [sheet.SheetId]).Pages);
        if (page.Owner.Font is not { } font) throw new SkipException("A PDF font is required.");
        string Shown(string value) => $"<{string.Concat(value.Select(c => font.GlyphOf(c).ToString("X4", CultureInfo.InvariantCulture)))}> Tj";

        Assert.Contains(Shown("N 2799"), page.Content);
        Assert.Contains(Shown("E 13062"), page.Content);
    }

    [SkippableFact]
    public void Render_CenteredNoteMaskCoversOnlyTheLaidOutText()
    {
        if (PdfFonts.TryFind(out _) is not { } font) throw new SkipException("A PDF font is required.");
        var page = new PdfDocument { Font = font }.AddPage(new(210, 297));
        var note = new RevitFileInfo.PlanNote("Heading", 20, 0.25, 0.5, 0.4, 0.1,
            false, false, true, 0, 71, false, [], 0, 0, 100, Centered: true);
        Assert.True(PlanPrinter.DrawTextNote(page, RvtDocument.FromInfo(new RevitFileInfo()), note,
            feet => feet * FeetToMillimetres, feet => feet * FeetToMillimetres));

        string[] mask = Assert.Single(page.Content.Split('\n'), line => line.EndsWith(" re f", StringComparison.Ordinal))
            .Split(' ');
        Assert.Equal(page.MeasureText(note.Text, 20 * 25.4 / 72) * 72 / 25.4,
            double.Parse(mask[2], CultureInfo.InvariantCulture), 3);
        Assert.InRange(double.Parse(mask[3], CultureInfo.InvariantCulture), 20, 40);
    }

    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void Render_SheetNoteUsesTheLayoutMetricsOfItsSavedFont(bool regularArial)
    {
        const double fontPoints = 20;
        const double millimetresPerPoint = 25.4 / 72;
        double size = fontPoints * millimetresPerPoint;
        if (PdfFonts.TryFind(out _) is not { } font
            || !string.Equals(font.Name, "Arial", StringComparison.OrdinalIgnoreCase)
            || !WindowsArialLayout.TryMeasureAtSize(" ", size, out _, out double arialAscent, out double arialPitch))
            throw new SkipException("Windows Arial metrics are required.");

        const int sheetId = 100;
        var note = new RevitFileInfo.PlanNote("First\nSecond", fontPoints, 0.25, 0.5, 0.4, 0.1,
            false, false, false, 0, 71, false, [], 0, 0, 101) { RegularArial = regularArial };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [new Element { Id = note.ElementId, SerializedOwnerDbViewId = sheetId }],
            PlanNotes = new Dictionary<int, List<RevitFileInfo.PlanNote>> { [sheetId] = [note] },
        });
        var page = new PdfDocument { Font = font }.AddPage(PdfPageSize.A4);

        Assert.True(SheetPrinter.DrawSheetNotes(page, document, sheetId, 0, 0));

        double x = note.X * FeetToMillimetres / millimetresPerPoint;
        double ascent = regularArial ? arialAscent : size * font.Ascent / font.UnitsPerEm;
        double pitch = regularArial ? arialPitch : note.HeightFeet * FeetToMillimetres / 2;
        double first = (note.Y * FeetToMillimetres - ascent) / millimetresPerPoint;
        double second = first - pitch / millimetresPerPoint;
        Assert.Contains(FormattableString.Invariant($" Tf {x:0.####} {first:0.####} Td"), page.Content);
        Assert.Contains(FormattableString.Invariant($" Tf {x:0.####} {second:0.####} Td"), page.Content);
    }

    [Fact]
    public void Render_DraftingImportPlacesNestedGraphicsAndClipsTheSavedHatch()
    {
        var sheet = Sheet(100, "A001", "Details");
        var view = View(30, "Drafting", 0);
        view.NativeRootClassName = "DBViewAnonDrafting";
        view.ViewCrop = new(0, 0, 0, [1, 0, 0], [0, 1, 0], [0, 0, -1], 0, 0, 10, 10, true);
        var viewport = Viewport(31, sheet.Id, view.Id, 100, 120);
        var import = new Element
        {
            Id = 32, SerializedOwnerDbViewId = view.Id, NativeRootClassName = "ImportInstance",
            Geometry = new() { Instances = [new() { SymbolId = 33, Transform = [0, -1, 0, 1, 0, 0, 0, 0, 1, 2, 3, 0] }] },
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [sheet, TitleBlock(51, sheet.Id, 50), TitleBlockType(50), view, viewport, import],
            ImportedCadGraphics = new Dictionary<int, IReadOnlyList<ImportedCadGraphic>>
            {
                [33] = [new ImportedCadGraphic.Instance(70, 34, [-1, 0, 0, 0, 1, 0, 0, 0, 1, 1, 0, 0]),
                    new ImportedCadGraphic.Path(71, [[0, 0, 0], [2, 0, 0]], false)],
                [34] = [new ImportedCadGraphic.Path(70, [[1, 0, 0], [0, 0, 0]], false),
                    new ImportedCadGraphic.Region(70,
                        [[[0, 0, 0], [3, 0, 0], [3, 3, 0], [0, 3, 0]], [[1, 1, 0], [2, 1, 0], [2, 2, 0], [1, 2, 0]]],
                        0, [new(0, 0, 0, 0.5)]),
                    new ImportedCadGraphic.Instance(70, 33, [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0])],
            },
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
            {
                [70] = (80, 33, 3, 1, 255, -3000010), [71] = (81, 33, 3, 1, 255, -3000010),
            },
            ViewHiddenCategories = new Dictionary<int, HashSet<int>> { [view.Id] = [81] },
        });

        var pdf = SheetComposer.Render(document, sheet.Id);
        var page = Assert.Single(pdf.Pages);
        Assert.Contains("283.4646 340.1575 86.4 86.4 re W n", page.Content);
        Assert.Contains("1 0 0 RG", page.Content);
        Assert.Contains("300.7446 366.0775 m 300.7446 374.7175 l S", page.Content);
        Assert.DoesNotContain("300.7446 383.3575 l S", page.Content);
        var pattern = Assert.Single(pdf.LinePatterns);
        Assert.Equal(0.5 * FeetToMillimetres / 100, pattern.Spacing, 8);
        Assert.Equal(-Math.PI / 2, pattern.Angle, 8);
        Assert.Contains(" scn\n", page.Content);
        Assert.Contains("f* Q\n", page.Content);
    }

    [Fact]
    public void Render_PlacesTheSavedOrthographicViewAtItsScaleAndHidesPartsOfAHiddenOwner()
    {
        var sheet = Sheet(100, "S203", "Pile section");
        var view = View(30, "3D pile", 0);
        view.Name = "3D pile";
        view.NativeRootClassName = "DBView3d";
        view.HasSavedOrthographicProjection = true;
        view.OrthographicDisplay = new(7, true, false, 0);
        view.ViewCrop = new(1, 2, 10, [0, -1, 0], [1, 0, 0], [0, 0, -1], -100, -100, 100, 100, false);
        var viewport = Viewport(31, sheet.Id, view.Id, 100, 120);
        var foundation = Surface(40, BuiltInCategory.OST_StructuralFoundation, 0);
        var stair = new Element { Id = 41, CategoryId = (int)BuiltInCategory.OST_Stairs };
        var run = Surface(42, BuiltInCategory.OST_StairsRuns, 30);
        run.SerializedOwningElementId = stair.Id;
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [sheet, TitleBlock(51, sheet.Id, 50), TitleBlockType(50), view, viewport, foundation, stair, run],
            ViewHiddenCategories = new Dictionary<int, HashSet<int>> { [view.Id] = [stair.CategoryId!.Value] },
        });

        var page = Assert.Single(SheetComposer.Render(document, sheet.Id).Pages);
        Assert.Single(page.Images);
        // Camera maps the surviving triangle to [103.048, 123.048] mm with width 3.048 and height 6.096; the image has
        // one pixel more on each side for the outer half of the edge strokes.
        Assert.Contains("q 9.6 0 0 18.2674 291.6246 348.3038 cm /Im0 Do Q", page.Content);

        static Element Surface(int id, BuiltInCategory category, double y) => new()
        {
            Id = id, CategoryId = (int)category,
            Geometry = new() { Faces = [new() { PlaneSurface = true, Normal = [0, 0, 1],
                OuterVertices = [[2, y, 0], [4, y, 0], [2, y + 1, 0]] }] },
        };
    }

    private static Element Wall(int id, int levelId, double x1, double y1, double x2, double y2)
    {
        var wall = new Element
        {
            Id = id,
            CategoryId = (int)BuiltInCategory.OST_Walls,
            Location = new LocationCurve
            {
                CurveType = "Line",
                StartPoint = [x1 / FeetToMillimetres, y1 / FeetToMillimetres, 0],
                EndPoint = [x2 / FeetToMillimetres, y2 / FeetToMillimetres, 0],
            },
        };
        Add(wall, BuiltInParameter.LEVEL_PARAM, StorageType.ElementId, levelId);
        Add(wall, BuiltInParameter.WALL_ATTR_WIDTH_PARAM, StorageType.Double, 200 / FeetToMillimetres);
        return wall;
    }

    // On a sheet the building of a site view and the stand-in of a 3D view are drawn in that view's phase.
    [Theory]
    [InlineData("Site", null)]
    [InlineData("Massing", "DBView3d")]
    public void Render_DrawsTheBuildingOfASheetsViewInThatViewsPhase(string name, string? viewClass)
    {
        string Print(int? secondWallPhase)
        {
            var view = View(30, name, 1);
            view.Name = name;
            view.NativeRootClassName = viewClass;
            view.NativeStoredParameterIds =
                [(int)BuiltInParameter.VIEW_PHASE, (int)BuiltInParameter.VIEW_PHASE_FILTER];
            Add(view, BuiltInParameter.VIEW_PHASE, StorageType.ElementId, 20);
            Add(view, BuiltInParameter.VIEW_PHASE_FILTER, StorageType.ElementId, 800);
            var filter = new Element { Id = 800, SerializedPhaseStatusPresentation = [0, 0, 2, 2, 1, 2, 0] };
            var terrain = new Element
            {
                Id = 400, CategoryId = (int)BuiltInCategory.OST_Topography,
                Geometry = new()
                {
                    Faces = [new() { Normal = [0, 0, 1], OuterVertices = [[-5, -5, 0], [40, -5, 0], [40, 40, 0], [-5, 40, 0]] }],
                },
            };
            List<Element> elements = [Sheet(100, "A101", "Plans"), TitleBlockType(300), TitleBlock(301, 100, 300),
                Viewport(200, 100, 30, 400, 300), view, filter, terrain, Level(1, "First"), Phased(500, 0, 10)];
            if (secondWallPhase is int phase) elements.Add(Phased(501, 6000, phase));
            var document = Document([.. elements]);
            document.RawData.SerializedProjectPhaseIds = [10, 20, 30];
            return Assert.Single(SheetComposer.Render(document, 100).Pages).Content;
        }

        Assert.NotEqual(Print(null), Print(20));
        Assert.Equal(Print(null), Print(30));

        static Element Phased(int id, double y, int phase)
        {
            var wall = Wall(id, 1, 0, y, 5000, y);
            double at = y / FeetToMillimetres;
            wall.Geometry = new()
            {
                Faces = [new() { Normal = [0, -1, 0], OuterVertices = [[0, at, 0], [16, at, 0], [16, at, 9], [0, at, 9]] }],
            };
            wall.SerializedCreatedPhaseId = phase;
            return wall;
        }
    }

    private static RvtDocument Document(params Element[] elements) =>
        RvtDocument.FromInfo(new RevitFileInfo { Elements = elements.ToList() });

    [Fact]
    public void Sheets_ReadsThePageFromTheTitleBlockExtent()
    {
        var document = Document(
            Sheet(100, "A101", "Plans"), TitleBlockType(300), TitleBlock(301, 100, 300));

        ComposedSheet sheet = Assert.Single(SheetComposer.Sheets(document));

        Assert.Equal(100, sheet.SheetId);
        Assert.Equal("A101", sheet.Number);
        Assert.Equal("Plans", sheet.Name);
        Assert.Equal(PdfPageSize.A1.Landscape.WidthMillimetres, sheet.Page.WidthMillimetres);
        Assert.Equal(594, sheet.Page.HeightMillimetres, 0);
    }

    [Fact]
    public void Sheets_ListsOnlyNumberedSheets()
    {
        var unnamed = new Element { Id = 101, CategoryId = (int)BuiltInCategory.OST_Sheets };
        Add(unnamed, BuiltInParameter.SHEET_NAME, StorageType.String, "No number");
        var document = Document(Sheet(100, "A101", "Plans"), unnamed, TitleBlockType(300), TitleBlock(301, 100, 300));

        Assert.Single(SheetComposer.Sheets(document));
    }

    [Fact]
    public void Render_UsesTheTitleBlockPaper()
    {
        var document = Document(
            Sheet(100, "A101", "Plans"), TitleBlockType(300), TitleBlock(301, 100, 300));

        PdfDocument pdf = SheetComposer.Render(document, 100);

        PdfPage page = Assert.Single(pdf.Pages);
        Assert.Equal(841, page.Size.WidthMillimetres, 0);
        Assert.Equal(594, page.Size.HeightMillimetres, 0);
    }

    [Theory]
    [InlineData(600, 840, 594, 2381.04, 1683.72, "0.9999646465", "0.0109090909 0")]
    [InlineData(600, 594, 840, 1683.72, 2381.04, "0.9999646465", "0 0.0109090909")]
    [InlineData(600, 1188, 840, 3367.44, 2381.04, "0.9999646465", "0 0.0109090909")]
    [InlineData(300, 840, 594, 2381.04, 1683.6, "0.9998933782", "0.0957575758 0")]
    [InlineData(300, 594, 840, 1683.6, 2381.04, "0.9998933782", "0 0.0957575758")]
    [InlineData(300, 1188, 840, 3367.44, 2381.04, "0.9999646465", "0 0.0109090909")]
    public void Render_FitsTheAuthoredMetricSheetToRevitPdfMedia(int exportDpi,
        double width, double height, double mediaWidth, double mediaHeight, string scale, string translation)
    {
        var type = TitleBlockType(300);
        type.BoundingBox = [0, 0, 0, width / FeetToMillimetres, height / FeetToMillimetres, 0];
        var document = Document(Sheet(100, "A101", "Plans"), type, TitleBlock(301, 100, 300));
        var sheet = Assert.Single(SheetComposer.Sheets(document));
        Assert.Equal(new PdfPageSize(width, height), sheet.Page);

        var pdf = SheetComposer.Render(document, sheet.SheetId, new SheetComposeOptions { ExportDpi = exportDpi });
        var (widthPoints, heightPoints) = Assert.Single(pdf.Pages).Size.InPoints;
        Assert.Equal(mediaWidth, widthPoints, 6);
        Assert.Equal(mediaHeight, heightPoints, 6);
        using var stream = new MemoryStream();
        pdf.Save(stream);

        // The page strokes with round caps from its first operator, as Revit's PDF export does.
        Assert.Contains($"{scale} 0 0 {scale} {translation} cm\n1 J\n", PdfTestContent.Read(stream.ToArray()));
    }

    [Fact]
    public void Render_RoundsTheMediaToTheSixHundredDpiGridWithoutOptions()
    {
        var type = TitleBlockType(300);
        type.BoundingBox = [0, 0, 0, 840 / FeetToMillimetres, 594 / FeetToMillimetres, 0];
        var document = Document(Sheet(100, "A101", "Plans"), type, TitleBlock(301, 100, 300));

        Assert.Equal(1683.72, Assert.Single(SheetComposer.Render(document, 100).Pages).Size.InPoints.Height, 6);
        Assert.Equal(1683.72, Assert.Single(
            SheetComposer.Render(document, 100, new SheetComposeOptions()).Pages).Size.InPoints.Height, 6);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-300)]
    public void Render_RejectsAnExportQualityThatIsNotPositive(int exportDpi)
    {
        var type = TitleBlockType(300);
        type.BoundingBox = [0, 0, 0, 840 / FeetToMillimetres, 594 / FeetToMillimetres, 0];
        var document = Document(Sheet(100, "A101", "Plans"), type, TitleBlock(301, 100, 300));

        var problem = Assert.Throws<ArgumentException>(
            () => SheetComposer.Render(document, 100, new SheetComposeOptions { ExportDpi = exportDpi }));
        Assert.Contains("positive number of dots per inch", problem.Message);
    }

    [Fact]
    public void Render_DrawsTheViewportPlanAndItsLabel()
    {
        var document = Document(
            Sheet(100, "A101", "Plans"),
            TitleBlockType(300), TitleBlock(301, 100, 300),
            View(400, "Level 1", 500), Level(500, "Level 1"),
            Wall(600, 500, 0, 0, 10000, 0), Wall(601, 500, 0, 0, 0, 8000),
            Viewport(700, 100, 400, 300, 300));

        PdfDocument pdf = SheetComposer.Render(document, 100);
        using var stream = new MemoryStream();
        pdf.Save(stream);
        string content = PdfTestContent.Read(stream.ToArray());

        Assert.Contains(" h B", content);  // the walls of the plan
        Assert.Contains(" re S", content);
        if (PdfFonts.TryFind(out _) != null)
        {
            Assert.Contains(" l S", content);  // the rule under the viewport title, which needs the font
            Assert.Contains("BT /F2", content);
            Assert.Contains(" Tj ET", content);
        }
    }

    [SkippableTheory]
    [InlineData(false, false, false, false, true)]
    [InlineData(true, false, false, false, false)]
    [InlineData(true, true, false, false, true)]
    [InlineData(true, true, true, false, false)]
    [InlineData(false, true, false, true, false)]
    public void Render_RoomLegendRespectsTheSavedInstanceAndVisibility(
        bool exact, bool saved, bool hideElement, bool hideCategory, bool expected)
    {
        var font = PdfFonts.TryFind(out _) ?? throw new SkipException("A PDF font is required.");
        var room = new Element
        {
            Id = 800, Name = "Office", CategoryId = (int)BuiltInCategory.OST_Rooms,
            SerializedSpaceBoundary = new GeometryData
            {
                Faces = [new() { Normal = [0, 0, 1], OuterVertices = [[1, 1, 0], [5, 1, 0], [5, 5, 0], [1, 5, 0]] }],
            },
        };
        Add(room, BuiltInParameter.ROOM_LEVEL_ID, StorageType.ElementId, 500);
        var legend = new Element
        {
            Id = 801, CategoryId = (int)BuiltInCategory.OST_ColorFillLegends, SerializedOwnerDbViewId = 400,
            RoomLegendOrigin = saved ? (7, 7) : null,
        };
        var document = Document(Sheet(100, "A101", "Plans"), View(400, "Level 1", 500), Level(500, "Level 1"),
            Wall(600, 500, 0, 0, 10000, 0), Wall(601, 500, 0, 0, 0, 8000),
            Viewport(700, 100, 400, 150, 150), room, legend);
        document.RawData.ElemTableIsExact = exact;
        if (hideElement)
            document.RawData.ViewHiddenElements = new Dictionary<int, HashSet<int>> { [400] = [801] };
        if (hideCategory)
            document.RawData.ViewHiddenCategories = new Dictionary<int, HashSet<int>>
                { [400] = [(int)BuiltInCategory.OST_ColorFillLegends] };

        var page = Assert.Single(SheetComposer.Render(document, 100).Pages);

        string glyphs = string.Concat("Room Legend".Select(c => font.GlyphOf(c).ToString("X4", CultureInfo.InvariantCulture)));
        Assert.Equal(expected, page.Content.Contains($"<{glyphs}> Tj ET", StringComparison.Ordinal));
    }

    [SkippableTheory]
    [InlineData("Change", 0, 5, 0)]
    [InlineData("Description", 1, 4, 681)]
    [InlineData("New Revision", 1, 5, 830)]
    public void Render_UsesSavedRevisionRowPitchAndHeadingAlignment(string heading, int alignment,
        double headerCapMm, int expectedLayoutWidth)
    {
        var font = PdfFonts.TryFind(out _) ?? throw new SkipException("A PDF font is required.");
        if (font.CapHeight <= 0 || !string.Equals(font.Name, "Arial", StringComparison.OrdinalIgnoreCase))
            throw new SkipException("The saved schedule uses regular Arial.");
        if (alignment == 1 && !WindowsArialLayout.TryMeasureAtSize("A", 136 * 25.4 / 384, out _, out _))
            throw new SkipException("Centered revision layout uses Windows Arial metrics.");

        const int sheet = 100, instance = 401, schedule = 402;
        var document = Document(Sheet(sheet, "A101", "Title"), TitleBlockType(300), TitleBlock(301, sheet, 300),
            new Element { Id = instance, CategoryId = (int)BuiltInCategory.OST_ScheduleGraphics,
                SerializedOwnerDbViewId = sheet });
        document.RawData.ScheduleInstances = new Dictionary<int, (int, double, double)>
            { [instance] = (schedule, 15 / FeetToMillimetres, 100 / FeetToMillimetres) };
        document.RawData.ScheduleTables = new Dictionary<int, TfBlockDeserializer.ScheduleTableDef>
        {
            [schedule] = new([(heading, 50 / FeetToMillimetres)], (int)BuiltInCategory.OST_Revisions,
                false, true, true, false, 0, 0, 0, [],
                [new([heading], 0, 0) { HeaderStyles = [new(headerCapMm * 96 / 25.4, alignment, 8, "Arial", 1)] }],
                30 / FeetToMillimetres)
            { RevisionCapHeightsFt = (headerCapMm / FeetToMillimetres, 4 / FeetToMillimetres) },
        };

        string content = Assert.Single(SheetComposer.Render(document, sheet).Pages).Content;
        string glyphs = string.Concat(heading.Select(c => font.GlyphOf(c).ToString("X4", CultureInfo.InvariantCulture)));
        double expectedX = alignment == 0 ? 15 + headerCapMm * 0.3 : 40 - expectedLayoutWidth * headerCapMm / 196;
        Assert.Contains($"{Pt(expectedX)} {Pt(100 - 1.42 * headerCapMm)} Td <{glyphs}> Tj ET", content);
        double lastRule = 100 - (headerCapMm + 2 * 4) * (23.0 / 12);
        Assert.Contains($"{Pt(15)} {Pt(lastRule)} m {Pt(65)} {Pt(lastRule)} l S", content);

        static string Pt(double mm) => (mm * 72 / 25.4).ToString("0.####", CultureInfo.InvariantCulture);
    }

    [SkippableFact]
    public void CircularAnnotation_DrawsTheBorderAndWrapsTheSavedBoldCaption()
    {
        var font = PdfFonts.TryFind(out _) ?? throw new SkipException("A PDF font is required.");
        if (!WindowsArialLayout.TryMeasureAtSize("W", 17.5 * 25.4 / 72, out _, out _, out _, bold: true)
            || !string.Equals(PdfFonts.TryFindBold()?.Name, "arialbd", StringComparison.OrdinalIgnoreCase))
            throw new SkipException("The comparison uses the Windows bold Arial baseline.");

        const double pointsPerFoot = 864;
        const double point = 25.4 / 72;
        var text = new TfBlockDeserializer.TitleBlockText(0, 0, 0, 0, 1, 1, 0,
            40.5 / pointsPerFoot, 32 / pointsPerFoot, 0, 0x280, []);
        var style = new RevitFileInfo.CircularAnnotationStyle(
            new(0, 0, 9 / pointsPerFoot, 0, 360, 0), 0, 0, 3, text, "WW", 17.5, 0xf0f0f0, true)
            { UsesArialLayout = true };
        var pdf = new PdfDocument { Font = font };
        var page = pdf.AddPage(PdfPageSize.A1.Landscape);

        CircularAnnotations.Draw(page, Document(), [new(100 * point, 100 * point, 1, style)], 1, x => x, y => y);

        string glyph = pdf.BoldFont!.GlyphOf('W').ToString("X4", CultureInfo.InvariantCulture);
        Assert.Equal(23, page.Content.Split(" l ", StringSplitOptions.None).Length - 1);
        Assert.Contains("h B\n", page.Content);
        Assert.Contains($"83.6875 Td <{glyph}> Tj ET", page.Content);
        Assert.Contains($"63.4375 Td <{glyph}> Tj ET", page.Content);
    }

    [SkippableFact]
    public void Render_PlacesAScheduleTitleAtItsSavedTopRightAlignment()
    {
        var font = PdfFonts.TryFind(out _) ?? throw new SkipException("A PDF font is required.");
        if (!string.Equals(font.Name, "Arial", StringComparison.OrdinalIgnoreCase)
            || !WindowsArialLayout.TryMeasureAtSize(" ", 12.5 * 25.4 / 72, out _, out _, out _))
            throw new SkipException("The comparison uses the measured Windows Arial baseline.");

        const int sheet = 100, instance = 401, schedule = 402;
        const string title = "Schedule title";
        const double pointsPerFoot = 12 * 72;
        var document = Document(Sheet(sheet, "A001", "Schedules"), TitleBlockType(300), TitleBlock(301, sheet, 300),
            new Element
            {
                Id = instance, CategoryId = (int)BuiltInCategory.OST_ScheduleGraphics, SerializedOwnerDbViewId = sheet,
            });
        document.RawData.ScheduleInstances = new Dictionary<int, (int, double, double)>
            { [instance] = (schedule, 100 / pointsPerFoot, 500 / pointsPerFoot) };
        document.RawData.ScheduleTables = new Dictionary<int, TfBlockDeserializer.ScheduleTableDef>
        {
            [schedule] = new([("Heading", 200 / pointsPerFoot)], (int)BuiltInCategory.OST_GenericModel,
                true, false, false, false, 0, 0, 20.25 / pointsPerFoot, [], [], 0)
            { TitleText = title, TitleStyle = new(12, 2, 0, "Arial", 1) },
        };

        var page = Assert.Single(SheetComposer.Render(document, sheet).Pages);
        string glyphs = string.Concat(title.Select(c => font.GlyphOf(c).ToString("X4", CultureInfo.InvariantCulture)));
        double rightInset = 297.75 - page.MeasureText(title, 12.5 * 25.4 / 72) * 72 / 25.4;
        string left = rightInset.ToString("0.####", CultureInfo.InvariantCulture);
        Assert.Contains($"{left} 487.4 Td <{glyphs}> Tj ET", page.Content);
    }

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Render_UsesSavedPlantingBodyStyleAndSpacerForGroupedRows(bool initialSpacer)
    {
        var font = PdfFonts.TryFind(out _) ?? throw new SkipException("A PDF font is required.");
        if (!string.Equals(font.Name, "Arial", StringComparison.OrdinalIgnoreCase))
            throw new SkipException("The saved schedule uses regular Arial.");

        const int sheet = 100, instance = 401, schedule = 402;
        const string mark = "T1";
        const double pointsPerFoot = 12 * 72;
        var plant = new Element { Id = 403, TypeId = 404, CategoryId = (int)BuiltInCategory.OST_Planting };
        var plantType = new Element { Id = 404, NativeRootClassName = "FamilySymbol" };
        Add(plantType, BuiltInParameter.ALL_MODEL_TYPE_MARK, StorageType.String, mark);
        Add(plantType, BuiltInParameter.ALL_MODEL_DESCRIPTION, StorageType.String, "Maple");
        string[] headings = ["Type Mark", "Common Name", "Count"];
        var document = Document(Sheet(sheet, "A101", "Site"), TitleBlockType(300), TitleBlock(301, sheet, 300),
            new Element
            {
                Id = instance, CategoryId = (int)BuiltInCategory.OST_ScheduleGraphics, SerializedOwnerDbViewId = sheet,
            },
            plant, plantType);
        document.RawData.ScheduleInstances = new Dictionary<int, (int, double, double)>
            { [instance] = (schedule, 100 / pointsPerFoot, 500 / pointsPerFoot) };
        document.RawData.ScheduleTables = new Dictionary<int, TfBlockDeserializer.ScheduleTableDef>
        {
            [schedule] = new(headings.Select(heading => (heading, 100 / pointsPerFoot)).ToList(),
                (int)BuiltInCategory.OST_Planting, false, true, true, true, 0, 0, 0, [],
                [new([.. headings], 1, 2) { UniformBodyStyle = new(12, 0, 0, "Arial", 1) }], 0)
            { RowBindings = new() { InitialSpacer = initialSpacer } },
        };

        string content = Assert.Single(SheetComposer.Render(document, sheet).Pages).Content;
        string glyphs = string.Concat(mark.Select(c => font.GlyphOf(c).ToString("X4", CultureInfo.InvariantCulture)));
        Assert.Contains($"102.7 452.9 Td <{glyphs}> Tj ET", content);
        Assert.Contains("100 448.25 m 400 448.25 l S", content);
        if (initialSpacer)
        {
            Assert.Contains("200 500 m 200 482.75 l S", content);
            Assert.Contains("200 465.5 m 200 448.25 l S", content);
            Assert.DoesNotContain("200 500 m 200 448.25 l S", content);
        }
        else
            Assert.Contains("200 500 m 200 448.25 l S", content);
    }

    // Grid lines ring every cell of a schedule, so one without an outline still closes its title and its rows.
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void Render_RingsAScheduleWithItsGridLines(bool grid, bool headed)
    {
        const int sheet = 100, instance = 401, schedule = 402;
        const double pointsPerFoot = 12 * 72;
        var document = Document(Sheet(sheet, "A101", "Notes"), TitleBlockType(300), TitleBlock(301, sheet, 300),
            new Element
            {
                Id = instance, CategoryId = (int)BuiltInCategory.OST_ScheduleGraphics, SerializedOwnerDbViewId = sheet,
            });
        document.RawData.ScheduleInstances = new Dictionary<int, (int, double, double)>
            { [instance] = (schedule, 100 / pointsPerFoot, 500 / pointsPerFoot) };
        document.RawData.ScheduleTables = new Dictionary<int, TfBlockDeserializer.ScheduleTableDef>
        {
            [schedule] = new([("Level", 100 / pointsPerFoot), ("Topic", 100 / pointsPerFoot)],
                (int)BuiltInCategory.OST_GenericModel, headed, headed, grid, false, 0, 0, 20 / pointsPerFoot, [],
                [new(["Level", "Topic"], 0, 1)], 0)
            { TitleText = "How" },
        };

        string content = Assert.Single(SheetComposer.Render(document, sheet).Pages).Content;

        if (!headed)
        {
            // One row alone, 17.244 points high.
            Assert.Contains("100 500 m 300 500 l S", content);
            Assert.Contains("100 500 m 100 482.756 l S", content);
            return;
        }
        // The title row from 500 down to 480 points, then the header and one row.
        string[] rules =
        [
            "100 500 m 300 500 l S", "100 500 m 100 480 l S", "300 500 m 300 480 l S",
            "100 480 m 100 445.512 l S", "200 480 m 200 445.512 l S", "300 480 m 300 445.512 l S",
        ];
        Assert.All(rules, rule => Assert.Equal(grid, content.Contains(rule, StringComparison.Ordinal)));
    }

    [Fact]
    public void Render_PlacesAnUncroppedPlanAtItsStoredOriginAndScale()
    {
        var view = View(400, "Level 1", 500);
        view.ViewCrop = new(3000 / FeetToMillimetres, 2000 / FeetToMillimetres, 0,
            [1, 0, 0], [0, 1, 0], [0, 0, -1], -10000, -10000, 10000, 10000, false);
        var document = Document(Sheet(100, "A101", "Plans"), TitleBlockType(300), TitleBlock(301, 100, 300),
            view, Level(500, "Level 1"), Wall(600, 500, 3000, 2000, 7000, 2000),
            Viewport(700, 100, 400, 300, 300));
        document.RawData.PlanNotes = new Dictionary<int, List<RevitFileInfo.PlanNote>>
        {
            [view.Id] = [new("Canopy", 10, 3400 / FeetToMillimetres, 3000 / FeetToMillimetres,
                0.1, 0.04, false, false, false, 0, (int)BuiltInCategory.OST_TextNotes, false,
                [new([3000 / FeetToMillimetres, 3000 / FeetToMillimetres, 0],
                    [3200 / FeetToMillimetres, 3000 / FeetToMillimetres, 0],
                    [3400 / FeetToMillimetres, 3000 / FeetToMillimetres, 0])], 0, 0, 800)],
        };

        var pdf = SheetComposer.Render(document, 100);
        string content = Assert.Single(pdf.Pages).Content;

        // The wall's top edge runs from (300, 301) to (340, 301) mm on the sheet.
        Assert.Contains("850.3937 853.2283 m 963.7795 853.2283 l", content);
        if (pdf.Font != null)
            Assert.Contains("850.3937 878.7402 m 856.063 878.7402 l", content);
    }

    [Fact]
    public void Render_PrintsAnUncroppedPlanPastTheTitleBlockStrip()
    {
        var view = View(400, "Level 1", 500);
        view.ViewCrop = new(3000 / FeetToMillimetres, 2000 / FeetToMillimetres, 0,
            [1, 0, 0], [0, 1, 0], [0, 0, -1], -10000, -10000, 10000, 10000, false);
        var document = Document(Sheet(100, "A101", "Plans"), TitleBlockType(300), TitleBlock(301, 100, 300),
            view, Level(500, "Level 1"), Wall(600, 500, 43000, 2000, 53000, 2000),
            Viewport(700, 100, 400, 300, 300));

        string content = Assert.Single(SheetComposer.Render(document, 100).Pages).Content;

        // The wall stands 700 to 800 mm from the left of the 841 mm sheet, where the title block strip is, and only
        // the page itself limits the view.
        Assert.Contains("0 0 2383.937 1683.7795 re W n", content);
        Assert.Contains("1984.252 853.2283 m 2267.7165 853.2283 l", content);
    }

    [Fact]
    public void Render_PaintsAReachingSectionLineOverTheViewsPlacedAfterItsPlan()
    {
        var plan = View(400, "Level 1", 500);
        var next = View(401, "Level 2", 501);
        foreach (var view in new[] { plan, next })
            view.ViewCrop = new(0, 0, 0, [1, 0, 0], [0, 1, 0], [0, 0, -1], -10000, -10000, 10000, 10000, false);
        var section = new Element
        {
            Id = 402, CategoryId = (int)BuiltInCategory.OST_Views, NativeRootClassName = "DBViewSection",
            Name = "Section", ViewOrigin = [0, 0, 0], ViewDirection = [-1, 0, 0], ViewVerticalDirection = [0, 0, 1],
            SectionViewerId = 900,
            ViewCrop = new(0, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0],
                -5000 / FeetToMillimetres, 0, 5000 / FeetToMillimetres, 10, true),
        };
        var document = Document(Sheet(100, "A101", "Plans"), TitleBlockType(300), TitleBlock(301, 100, 300),
            plan, next, section, Level(500, "Level 1"), Level(501, "Level 2"),
            Wall(600, 500, 0, 0, 10000, 0), Wall(601, 501, 0, 0, 10000, 0),
            Viewport(700, 100, 400, 200, 300), Viewport(701, 100, 401, 400, 300));
        document.RawData.SectionViews = new Dictionary<int, (int, double, IReadOnlyList<double[]>?)>
        {
            [900] = (-1, 0.01,
                [[0, -2000 / FeetToMillimetres, 0], [0, 2000 / FeetToMillimetres, 0]]),
        };

        string content = Assert.Single(SheetComposer.Render(document, 100).Pages).Content;

        // The section line of the first plan stands at x 200 mm; the wall of the second view starts at x 400 mm.
        int line = content.IndexOf("566.9291 708.6614 m 566.9291 992.126 l", StringComparison.Ordinal);
        int wall = content.IndexOf("1133.8583 853.2283 m 1417.3228 853.2283 l", StringComparison.Ordinal);
        Assert.True(wall >= 0, "The wall of the second view was not drawn");
        Assert.True(line > wall, $"The section line at {line} is not drawn over the second view at {wall}");
    }

    [Fact]
    public void Render_RejectsAnElementThatIsNotANumberedSheet()
    {
        var document = Document(TitleBlockType(300));

        var error = Assert.Throws<InvalidOperationException>(() => SheetComposer.Render(document, 300));
        Assert.Contains("not a numbered sheet", error.Message);
    }

    [SkippableFact]
    public void Render_DrawsViewportTitlesAtTheirStoredOriginAndLength()
    {
        // The South viewport's title extension line: the file stores its origin on the sheet and its length
        // (m_labelOrigin, m_labelLength), and the reference inks it 1485 pt long at y579.4 (x102.9..1588.1).
        // In PDF points (bottom-up): x 102.9, y 1104.3, length 1485.
        string? path = TestFiles.TryFind("Test_2022.rvt") ?? TestFiles.TryFind("rac_basic_sample_project.rvt");
        if (path == null) throw new SkipException("Private fixture 'Test_2022.rvt' is not available.");
        var document = RvtDocument.Open(path);
        Element? sheet = null;
        foreach (var e in document.Elements)
            if (e.CategoryId == (int)BuiltInCategory.OST_Sheets
                && e.LookupParameter(BuiltInParameter.SHEET_NUMBER)?.Value as string == "A103") sheet = e;
        Assert.NotNull(sheet);

        var titled = document.Elements.Where(element => element.OwnerViewId == sheet.Id
            && element.CategoryId == (int)BuiltInCategory.OST_Viewports
            && element.LookupParameter(BuiltInParameter.VIEWPORT_DETAIL_NUMBER)?.Value is string { Length: > 0 }).ToList();
        Assert.Equal(2, titled.Count);
        foreach (var viewport in titled)
        {
            var title = Assert.Contains(viewport.Id, document.RawData.ViewportTitles!);
            Assert.True(title.ShowLabel);
            Assert.True(title.ShowExtensionLine);
            var style = Assert.Contains(title.SymbolId, document.RawData.ViewportTitleStyles!);
            Assert.Equal(2, style.Arcs.Count);
            Assert.Contains(style.Labels, entry => entry.Label.ParamId == (int)BuiltInParameter.VIEWPORT_VIEW_NAME
                && entry.FontPoints == 24 && entry.Wrap);
            Assert.Contains(style.Labels, entry => entry.Label.ParamId == (int)BuiltInParameter.VIEWPORT_SCALE
                && entry.FontPoints == 16);
        }

        PdfDocument pdf = SheetComposer.Render(document, sheet.Id);
        using var stream = new MemoryStream();
        pdf.Save(stream);
        string content = PdfTestContent.Read(stream.ToArray());
        if (pdf.Font != null)
        {
            Assert.Contains("BT /F2 24 Tf ", content);
            Assert.Contains("BT /F2 16 Tf ", content);
        }

        bool found = false;
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(
            content, @"([\d.]+) ([\d.]+) m ([\d.]+) ([\d.]+) l S"))
        {
            double x1 = double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            double y1 = double.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
            double x2 = double.Parse(m.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture);
            double y2 = double.Parse(m.Groups[4].Value, System.Globalization.CultureInfo.InvariantCulture);
            if (Math.Abs(y2 - y1) < 0.5 && Math.Abs(x2 - x1) is >= 1475 and <= 1495 && Math.Abs(y1 - 1104.3) < 12)
                found = true;
        }
        Assert.True(found, "South title extension line (1485 pt at y1104.3) not drawn.");
    }

    [SkippableFact]
    public void Render_DrawsOffPageWindowedDetailsAboveTheirTitles()
    {
        // The four A104 wall/roof/foundation details sit off the drawable page in the file, but Revit prints
        // them in a bottom row above their own titles. The composer anchors each frame on its decoded title
        // label instead of dropping the viewport.
        string? path = TestFiles.TryFind("Test_2022.rvt") ?? TestFiles.TryFind("rac_basic_sample_project.rvt");
        if (path == null) throw new SkipException("Private fixture 'Test_2022.rvt' is not available.");
        var document = RvtDocument.Open(path);
        Element? sheet = null;
        foreach (var e in document.Elements)
            if (e.CategoryId == (int)BuiltInCategory.OST_Sheets
                && e.LookupParameter(BuiltInParameter.SHEET_NUMBER)?.Value as string == "A104") sheet = e;
        Assert.NotNull(sheet);

        var views = ElevationPrinter.Views(document);
        var unshaded = Assert.IsAssignableFrom<IReadOnlySet<int>>(document.RawData.UnshadedHiddenLineViews);
        var roof = Assert.Single(views, view => view.Name == "Typical Wall Roof Connection");
        var foundation = Assert.Single(views, view => view.Name == "Typical Foundation Detail");
        var section = Assert.Single(views, view => view.Name == "Building Section");
        Assert.Contains(roof.ViewId, unshaded);
        Assert.Contains(foundation.ViewId, unshaded);
        Assert.DoesNotContain(section.ViewId, unshaded);

        PdfDocument pdf = SheetComposer.Render(document, sheet.Id);
        using var stream = new MemoryStream();
        pdf.Save(stream);
        string content = PdfTestContent.Read(stream.ToArray());

        // Detail linework inks in the bottom band (above the titles at y~106): any stroked segment there
        // comes from a relocated detail, since no other A104 viewport draws that low.
        bool found = false;
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(
            content, @"([\d.]+) ([\d.]+) m ([\d.]+) ([\d.]+) l S"))
        {
            double y1 = double.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
            double y2 = double.Parse(m.Groups[4].Value, System.Globalization.CultureInfo.InvariantCulture);
            if (y1 > 150 && y1 < 320 && y2 > 150 && y2 < 320) found = true;
        }
        Assert.True(found, "No relocated detail linework in the bottom band.");
        Assert.Matches(@"BT /F\d+ 8 Tf 64\d\.\d+ 88\d\.\d+ Td (?:\(A104\)|<[0-9A-F]+>) Tj ET", content);
    }

    private static SitePrinter.SiteContent Site(
        List<List<(double X, double Y)>>? topography = null,
        List<(double X1, double Y1, double X2, double Y2, double Z)>? contours = null,
        List<SitePrinter.SitePlant>? plants = null,
        List<List<(double X, double Y)>>? entourage = null)
    {
        topography ??= new();
        contours ??= new();
        plants ??= new();
        entourage ??= new();
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        void Grow(double x, double y)
        {
            minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
            minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
        }
        foreach (var polygon in topography) foreach (var point in polygon) Grow(point.X, point.Y);
        foreach (var line in contours) { Grow(line.X1, line.Y1); Grow(line.X2, line.Y2); }
        foreach (var plant in plants) { Grow(plant.X - plant.Radius, plant.Y - plant.Radius); Grow(plant.X + plant.Radius, plant.Y + plant.Radius); }
        foreach (var polygon in entourage) foreach (var point in polygon) Grow(point.X, point.Y);
        if (minX > maxX) { minX = minY = 0; maxX = maxY = 1; }
        return new SitePrinter.SiteContent(topography, contours, plants, entourage, minX, minY, maxX, maxY);
    }

    private static PlanPrinter.PlanContent Building(double minX, double minY, double maxX, double maxY) =>
        new([], [], [], new(), new(), new(), new(), new(), new(), new(), new(),
            minX, minY, maxX, maxY);

    [Fact]
    public void KeepSiteNearBuilding_DropsContextBeyondTheBuildingAir()
    {
        var site = Site(
            topography: new()
            {
                new() { (50000, 50000), (60000, 50000), (55000, 60000) },
                new() { (4000, 3000), (6000, 3000), (5000, 5000) },
            },
            contours: new() { (50000, 50000, 51000, 51000, 0), (4500, 3500, 5500, 3500, 0) },
            plants: [new(80000, 80000, 500, "Tree", "T1"), new(5000, 4000, 500, "Bush", "T2")],
            entourage: new() { new() { (90000, 90000), (91000, 90000) }, new() { (4800, 4200), (4900, 4200) } });
        var building = Building(0, 0, 10000, 8000);

        SitePrinter.SiteContent kept = SheetComposer.KeepSiteNearBuilding(site, building);

        Assert.Equal(1, kept.Topography.Count);
        Assert.Single(kept.Contours);
        Assert.Single(kept.Plants);
        Assert.Single(kept.Entourage);
        // The kept context stays inside the building plus its air; the bounds still hold the building.
        Assert.Equal(0, kept.MinX);
        Assert.Equal(0, kept.MinY);
        Assert.Equal(10000, kept.MaxX);
        Assert.Equal(8000, kept.MaxY);
    }

    [Fact]
    public void KeepSiteNearBuilding_KeepsEverythingWhenNothingWouldRemain()
    {
        var site = Site(
            topography: new() { new() { (50000, 50000), (60000, 50000), (55000, 60000) } },
            plants: [new(80000, 80000, 500, "Tree", "T1")]);
        var building = Building(0, 0, 10000, 8000);

        SitePrinter.SiteContent kept = SheetComposer.KeepSiteNearBuilding(site, building);

        Assert.Same(site, kept);
    }

    [Fact]
    public void Render_DrawsSitePropertyBoundaryOverTheRoofInsideTheCrop()
    {
        var sheet = Sheet(100, "A101", "Site");
        var level = Level(20, "Level 1");
        var view = View(30, "Site", level.Id);
        view.Name = "Site";
        view.ViewCrop = new(0, 0, 0, [1, 0, 0], [0, 1, 0], [0, 0, -1], 0, 0, 10, 10, true);
        var roof = new Element
        {
            Id = 40,
            CategoryId = (int)BuiltInCategory.OST_Roofs,
            Geometry = new GeometryData
            {
                Faces = [new GeoFace
                {
                    Normal = [0, 0, 1],
                    OuterVertices = [[2, 2, 5], [8, 2, 5], [8, 8, 5], [2, 8, 5]],
                }],
            },
        };
        var boundary = new Element
        {
            Id = 41,
            CategoryId = (int)BuiltInCategory.OST_SitePropertyLineSegment,
            SitePropertyCurve = [(-2, 5), (12, 5)],
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [sheet, level, view, Viewport(31, sheet.Id, view.Id, 100, 120),
                roof, boundary, TitleBlock(51, sheet.Id, 50), TitleBlockType(50)],
            OpaquePlanViews = new HashSet<int> { view.Id },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [view.Id] = ([20, 20, 0], [level.Id, level.Id, level.Id]) },
        });

        string pdf = Assert.Single(SheetComposer.Render(document, sheet.Id).Pages).Content;
        int cropStart = pdf.IndexOf("283.4646 340.1575 86.4 86.4 re W n", StringComparison.Ordinal);
        int roofFill = pdf.IndexOf("1 g\n", StringComparison.Ordinal);
        int boundaryStroke = pdf.IndexOf("266.1846 383.3575 m 387.1446 383.3575 l S", StringComparison.Ordinal);
        Assert.True(cropStart >= 0, pdf);
        Assert.True(roofFill > cropStart, pdf);
        Assert.True(boundaryStroke > roofFill, pdf);
        Assert.Contains("266.1846 383.3575 m 387.1446 383.3575 l S\nQ\n", pdf);
    }

    [Fact]
    public void KeepSiteNearBuilding_PreservesAuthoredPropertyBoundary()
    {
        var site = Site(topography: [[(4000, 3000), (6000, 3000), (5000, 5000)]]) with
        {
            PropertyLines = [[(-20000, -15000), (30000, 25000)]],
        };

        var kept = SheetComposer.KeepSiteNearBuilding(site, Building(0, 0, 10000, 8000));

        Assert.Same(site.PropertyLines, kept.PropertyLines);
        Assert.Equal((-20000, -15000, 30000, 25000), (kept.MinX, kept.MinY, kept.MaxX, kept.MaxY));
    }

    [SkippableFact]
    public void SampleFile_PrintReadsRenderSizeSiteBoundaryAndRoomGraphics()
    {
        string? path = TestFiles.TryFind("Test_2022.rvt");
        if (path == null) throw new SkipException("Private fixture 'Test_2022.rvt' is not available.");
        var document = RvtDocument.Open(path);
        var title = Assert.Single(SheetComposer.Sheets(document), sheet => sheet.Number == "A001");
        var page = Assert.Single(SheetComposer.RenderSheets(document, [title.SheetId]).Pages);
        Assert.Equal(6, page.Images.Count);
        Assert.Contains("1275.84 0 0 696.96", page.Content);
        var logo = Assert.Single(page.Images, image => image.Width == 1063);
        Assert.Equal(206, logo.Height);
        string drawing = $" /Im{page.Images.IndexOf(logo)} Do Q";
        string[] logoMatrix = page.Content.Split('\n')
            .Single(line => line.EndsWith(drawing, StringComparison.Ordinal)).Split(' ');
        Assert.InRange(double.Parse(logoMatrix[1], System.Globalization.CultureInfo.InvariantCulture), 251.63, 251.66);
        Assert.InRange(double.Parse(logoMatrix[4], System.Globalization.CultureInfo.InvariantCulture), 48.75, 48.78);
        var shapes = Assert.IsAssignableFrom<IReadOnlyDictionary<int, List<RevitFileInfo.CircularAnnotation>>>(
            document.RawData.CircularAnnotations);
        Assert.Equal(41, shapes.Values.Sum(group => group.Count));
        var siteView = Assert.Single(document.Elements, view => view.Name == "Site" && view.ViewCrop != null);
        var siteCrop = Assert.IsType<ViewCropFrame>(siteView.ViewCrop);
        Assert.False(siteView.ViewAnnotationCropActive);
        Assert.Equal(4, CircularAnnotations.Project(document, siteView.Id, siteCrop.Right, siteCrop.Up).Count);
        var light = Assert.Contains(siteView.Id, document.RawData.ViewGroundShadows!);
        Assert.Equal(135 * Math.PI / 180, light.Azimuth, 9);
        Assert.Equal(35 * Math.PI / 180, light.Altitude, 9);
        Assert.Equal(17, SitePrinter.CollectTags(document, siteView.Id, siteCrop).Count);
        var compass = Assert.Single(Assert.Contains(siteView.Id, document.RawData.PlanOutlineAnnotations!),
            outline => outline.Lines.Count == 3 && outline.Arcs.Count == 2);
        var compassPose = CircularAnnotations.ProjectTransform(compass.Transform, siteCrop.Right, siteCrop.Up);
        Assert.Equal(200, compassPose!.Value.Factor, 8);
        var contourSite = Assert.IsType<SitePrinter.SiteContent>(SitePrinter.Collect(document, siteView.Id));
        Assert.Contains(0, contourSite.NativePrimaryLevels!);
        Assert.InRange(contourSite.Contours.Count, 240, 250);
        Assert.True(PenWidths.TryGetPenNumber(document, (int)BuiltInCategory.OST_TopographyContours, false, out int primaryPen));
        Assert.Equal(6, primaryPen);
        Assert.True(PenWidths.TryGetPenNumber(document, (int)BuiltInCategory.OST_SecondaryTopographyContours, false, out int secondaryPen));
        Assert.Equal(1, secondaryPen);
        var contourLabels = Assert.Contains(siteView.Id, document.RawData.SiteContourLabels!);
        Assert.Equal([-5000, -5000, 0, 0, 1000, 2000, 3000, 4000],
            contourLabels.Select(label => (int)Math.Round(label.Position[2] * FeetToMillimetres)).Order().ToArray());
        Assert.All(contourLabels, label => Assert.Equal(1.5, label.TextHeightFeet * FeetToMillimetres, 8));
        Assert.Equal((1, 1), document.RawData.PropertyBearingFormat);
        var propertyTags = Assert.Contains(siteView.Id, document.RawData.SitePropertyTags!);
        Assert.Equal(6, propertyTags.Count);
        Assert.Single(propertyTags, tag => document.GetElement(tag.ElementId)?.SitePropertyArcCenter != null);
        var propertyStyle = Assert.Contains(Assert.Single(propertyTags.Select(tag => tag.SymbolId).Distinct()),
            document.RawData.SitePropertyTagStyles!);
        var distanceLabel = Assert.Single(propertyStyle, entry =>
            entry.Label.ParamId == (int)BuiltInParameter.PROPERTY_SEGMENT_DISTANCE);
        Assert.Equal(0.01, distanceLabel.Label.SingleParameterFormat!.Accuracy);
        var roof = Assert.IsType<SitePrinter.SiteGraphics>(SitePrinter.CollectOpaqueGraphics(document, siteView.Id, siteCrop));
        var roofFaces = roof.Surfaces.Where(face => face.Category == BuiltInCategory.OST_Roofs).ToArray();
        Assert.Contains(roofFaces, face => face.Rings.Count > 1 && face.Grid != null);
        var roofGrids = roofFaces.Select(face => face.Grid).OfType<FillHatch.ModelGrid>().ToArray();
        Assert.Equal(2, roofGrids.Length);
        Assert.All(roofGrids, grid =>
        {
            Assert.Equal(2 * FeetToMillimetres, grid.Spacing, 6);
            Assert.Equal(0, Math.Cos(grid.Angle) * siteCrop.Right[0] + Math.Sin(grid.Angle) * siteCrop.Up[0], 8);
            var worldX = grid.X * siteCrop.Right[0] + grid.Y * siteCrop.Up[0];
            var phase = (worldX % grid.Spacing + grid.Spacing) % grid.Spacing;
            Assert.Equal(0.72121917874 * FeetToMillimetres, phase, 4);
        });
        Assert.NotEmpty(roof.GroundShadows);
        Assert.Equal(6, page.Content.Split('\n').Count(line => line == "0.3137 0.5333 0.8157 rg"));
        var schedule = Assert.Single(SheetComposer.SchedulesOnSheet(document, document.GetElement(title.SheetId)!),
            schedule => schedule.Title == "How do I");
        var guide = Assert.Contains(schedule.ScheduleId, document.RawData.EvaluatedScheduleRows!);
        Assert.Equal(41, guide.Count);
        Assert.All(guide[0], value => Assert.Equal(new RevitFileInfo.ScheduleCellValue(""), value));
        Assert.Equal([new("01 - Basic"), new("Add levels to the project."), new("Elevations - East"), new("", false)], guide[1]);
        Assert.Equal([new("03 - Advanced"), new("Use the sun path."), new("Sheet - A101"), new("", false)], guide[^1]);

        var site = SitePrinter.Collect(document);
        Assert.NotNull(site);
        Assert.NotNull(site.PropertyLines);
        Assert.Equal(6, site.PropertyLines.Count);
        var arc = Assert.Single(site.PropertyLines, line => line.Count > 2);
        Assert.Equal(83.41777 * FeetToMillimetres, arc[0].X, 2);
        Assert.Equal(-32.11147 * FeetToMillimetres, arc[^1].X, 2);
        var sitePage = new PdfDocument().AddPage(PdfPageSize.A1.Landscape);
        SitePrinter.DrawContent(sitePage, site, 200, 0, 0, document);
        Assert.Contains("q 1 J 1 j\n[", sitePage.Content);
        Assert.Contains(" 13.5 18 13.5 18 13.5 ", sitePage.Content);

        var legends = document.Elements.Where(e => e.RoomLegendOrigin.HasValue).OrderBy(e => e.Id).ToList();
        Assert.Equal(2, legends.Count);
        var origin = Assert.IsType<(double X, double Y)>(legends[0].RoomLegendOrigin);
        Assert.Equal(-12.42004, origin.X, 3);
        var style = Assert.IsType<(double Width, double Height)>(document.GetElement(legends[0].TypeId)?.ColorLegendSwatch);
        Assert.Equal(9.5, style.Width * FeetToMillimetres, 2);
        Assert.Equal(9.5, style.Height * FeetToMillimetres, 2);

        var plan = PlanPrinter.Views(document).Single(view => view.ViewId == legends[0].OwnerViewId);
        var rooms = PlanPrinter.CollectLevel(document, plan.LevelId, plan.ViewId);
        Assert.NotNull(rooms);
        var kitchen = Assert.Single(rooms.Rooms, room => room.Name == "Kitchen & Dining");
        Assert.Equal("101", kitchen.Number);
        Assert.InRange(kitchen.AreaSquareFeet * 0.09290304, 72.5, 73.5);
        Assert.NotNull(rooms.RoomColors);
        Assert.Equal(new PdfColor(209 / 255.0, 203 / 255.0, 182 / 255.0),
            PlanPrinter.RoomFill(kitchen.Name, rooms.RoomColors));

        foreach (var level in PlanPrinter.Views(document).Where(view => view.Name is "Level 1" or "Level 2"))
        {
            var view = Assert.IsType<Element>(document.GetElement(level.ViewId));
            var crop = Assert.IsType<ViewCropFrame>(view.ViewCrop);
            Assert.False(view.ViewAnnotationCropActive);
            var grids = PlanPrinter.CollectPlanGrids(document, view, crop, level.Scale);
            Assert.NotNull(grids);
            bool firstFloor = level.Name == "Level 1";
            Assert.Contains(level.ViewId, document.RawData.OpaquePlanViews!);
            var savedRange = Assert.Contains(level.ViewId, document.RawData.PlanViewRanges!);
            Assert.Equal(firstFloor ? -4 : level.LevelId, savedRange.LevelIds[2]);
            if (!firstFloor)
            {
                var section = Assert.Single(document.Elements, element =>
                    element.Name == "Building Section" && element.SectionViewerId.HasValue);
                Assert.Contains(section.SectionViewerId!.Value, document.RawData.ViewHiddenElements![level.ViewId]);
                Assert.DoesNotContain(ElevationPrinter.SectionMarks(document, level.ViewId, level.Scale),
                    mark => mark.Name == "Building Section");
            }

            var dimensions = PlanPrinter.CollectPlanDimensions(document, level.ViewId, crop, level.Scale);
            Assert.Equal(2, dimensions.Count);
            var topChain = Assert.Single(dimensions, dimension => dimension.Labels.Length == 6);
            Assert.All(topChain.Labels, label => Assert.Equal("3000", label));
            Assert.Equal(firstFloor ? 23.638116 : 15.232923, topChain.Dimension.Origin[1], 6);
            var sideChain = Assert.Single(dimensions, dimension => dimension.Labels.Length != 6);
            Assert.Equal(firstFloor ? new[] { "3000", "3000" } : ["3000", "3000", "3000", "3000", "6000"],
                sideChain.Labels);

            var openingTags = Assert.Contains(level.ViewId, document.RawData.PlanOpeningTags!);
            Assert.Equal(firstFloor ? 13 : 18, openingTags.Count);
            Assert.Equal(firstFloor ? 8 : 7, openingTags.Count(tag =>
                document.GetElement(tag.ElementId)?.CategoryId == (int)BuiltInCategory.OST_Windows));
            foreach (var openingTag in openingTags)
            {
                var element = Assert.IsType<Element>(document.GetElement(openingTag.ElementId));
                var openingStyle = Assert.Contains(openingTag.SymbolId, document.RawData.PlanOpeningTagStyles!);
                Assert.Equal(12, openingStyle.FontPoints);
                bool window = element.CategoryId == (int)BuiltInCategory.OST_Windows;
                Assert.Equal(window ? (int)BuiltInParameter.ALL_MODEL_TYPE_MARK : (int)BuiltInParameter.ALL_MODEL_MARK,
                    openingStyle.Label.ParamId);
                Assert.Equal(window ? 6 : 2, openingStyle.Lines.Count);
                Assert.Equal(window ? 0 : 2, openingStyle.Arcs.Count);
                var valueOwner = window ? document.GetElement(element.TypeId) : element;
                Assert.False(string.IsNullOrEmpty(valueOwner?.LookupParameter(
                    (BuiltInParameter)openingStyle.Label.ParamId)?.Value as string));
            }

            var tags = Assert.Contains(level.ViewId, document.RawData.PlanRoomTags!);
            var roomTagStyles = Assert.IsAssignableFrom<IReadOnlyDictionary<int, RevitFileInfo.PlanRoomTagStyle>>(
                document.RawData.PlanRoomTagStyles);
            Assert.Equal(firstFloor ? 6 : 8, tags.Count);
            Assert.Equal(firstFloor ? 3 : 4, tags.Count(tag => roomTagStyles[tag.SymbolId].Lines.Count == 4));
            Assert.Equal(firstFloor ? 0 : 1, tags.Count(tag => tag.LeaderEnd != null));
            if (!firstFloor)
            {
                var linen = Assert.Single(tags, tag => tag.LeaderEnd != null);
                Assert.Equal(17.710364, linen.LeaderEnd!.Value.X, 6);
                Assert.Equal(3.123749, linen.LeaderEnd.Value.Y, 6);
                Assert.Equal(2.387087, linen.LeaderAnchor!.Value.Y, 6);
            }
            foreach (var tag in tags)
            {
                var tagStyle = Assert.Contains(tag.SymbolId, roomTagStyles);
                Assert.Equal(tagStyle.Lines.Count == 4 ? 3 : 1, tagStyle.Labels.Count);
                Assert.All(tagStyle.Labels, label => Assert.Equal(12, label.FontPoints));
            }
            if (firstFloor)
            {
                var kitchenTag = Assert.Single(tags, tag => tag.RoomId == 857279);
                Assert.Equal(1.974727, kitchenTag.X, 6);
                Assert.Equal(4.187897, kitchenTag.Y, 6);
            }

            var notes = Assert.Contains(level.ViewId, document.RawData.PlanNotes!);
            Assert.Equal(firstFloor ? 3 : 4, notes.Count);
            Assert.All(notes, note =>
            {
                Assert.True(note.HasBorder);
                Assert.Equal(14, note.FontPoints);
            });
            Assert.Equal(2, notes.Sum(note => note.Leaders.Count));
            Assert.All(notes.Where(note => note.Leaders.Count > 0), note => Assert.True(note.ArcLeaders));

            Assert.Equal(firstFloor ? 17 : 13, grids.Sum(grid => (grid.StartBubble ? 1 : 0) + (grid.EndBubble ? 1 : 0)));
            var gridA = Assert.Single(grids, grid => grid.Name == "A");
            Assert.Equal(firstFloor, gridA.StartBubble);
            Assert.True(gridA.EndBubble);
            Assert.Equal(6.5, gridA.Radius, 5);
            Assert.Null(gridA.StartLeader);
            if (firstFloor)
            {
                Assert.NotNull(gridA.EndLeader);
                Assert.Equal(12.29395011, gridA.EndLeader.Anchor[1], 7);
            }
            else
            {
                Assert.Null(gridA.EndLeader);
            }
        }
    }

    [SkippableFact]
    public void Render_UsesSavedViewportTitleAndRuleVisibility()
    {
        if (PdfFonts.TryFind(out _) == null) throw new SkipException("An embedded PDF font is required.");
        var viewport = Viewport(200, 100, 300, 50, 60);
        viewport.ViewportLabelOrigin = [0.25, 0.25, 0];
        viewport.ViewportLabelLength = 0.50;
        var view = View(300, "Plan", 0);
        var titles = new Dictionary<int, RevitFileInfo.ViewportTitle> { [200] = new(400, true, false, null) };
        var label = new TfBlockDeserializer.TitleBlockLabel(0, 0, 0, 0, 1, 1, 0, 0.03, 0.3, 0, 0,
            (int)BuiltInParameter.VIEWPORT_VIEW_NAME, "", "");
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [Sheet(100, "A101", "Plan"), viewport, view],
            ViewportTitles = titles,
            ViewportTitleStyles = new Dictionary<int, RevitFileInfo.ViewportTitleStyle>
            {
                [400] = new([(label, 24, false)], [], [])
            }
        });
        var image = new PdfRasterImage(1, 1, [20, 40, 60]);
        var options = new SheetComposeOptions
        {
            DrawPageFrame = false,
            ViewportImages = new Dictionary<int, SheetViewportImage> { [200] = new(image, 20, 30, 40, 50) }
        };
        string titleOnly = Assert.Single(SheetComposer.Render(document, 100, options).Pages).Content;
        Assert.Contains("BT /F2 24 Tf ", titleOnly);
        Assert.DoesNotContain(" l S", titleOnly);

        titles[200] = titles[200] with { ShowExtensionLine = true };
        string withRule = Assert.Single(SheetComposer.Render(document, 100, options).Pages).Content;
        Assert.Contains("216 216 m 648 216 l S", withRule);

        titles[200] = titles[200] with { ShowLabel = false };
        string hidden = Assert.Single(SheetComposer.Render(document, 100, options).Pages).Content;
        options.DrawViewLabels = false;
        Assert.Equal(Assert.Single(SheetComposer.Render(document, 100, options).Pages).Content, hidden);
    }

    [SkippableFact]
    public void Render_SavedTitlePrintsTheFixedTextOfItsFamilyInItalic()
    {
        var font = PdfFonts.TryFind(out _) ?? throw new SkipException("An embedded PDF font is required.");
        var slanted = PdfFonts.TryFindNamed("Arial", false, true) ?? throw new SkipException("Arial Italic is required.");
        var viewport = Viewport(200, 100, 300, 50, 60);
        viewport.ViewportLabelOrigin = [0.25, 0.25, 0];
        var label = new TfBlockDeserializer.TitleBlockLabel(0, 0, 0, 0, 1, 1, 0, 0.03, 0.3, 0, 0,
            (int)BuiltInParameter.VIEWPORT_VIEW_NAME, "", "");
        // A centred note that hangs from its anchor, to the right of the title origin and under the rule.
        var note = new TfBlockDeserializer.TitleBlockText(0.05, -0.003, 0, 0, 1, 1, 0, 0.0126, 0.056, 0, 0x2281,
            System.Text.Encoding.ASCII.GetBytes(@"{\rtf1\ansi{\fonttbl{\f0 Arial;}}\qc\i\fs19 NO SCALE\par}"));
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [Sheet(100, "A101", "Plan"), viewport, View(300, "Detail", 0)],
            ViewportTitles = new Dictionary<int, RevitFileInfo.ViewportTitle> { [200] = new(400, true, false, null) },
            ViewportTitleStyles = new Dictionary<int, RevitFileInfo.ViewportTitleStyle>
            {
                [400] = new([(label, 24, false)], [], [])
            },
            TitleBlockTexts = new Dictionary<int, IReadOnlyList<TfBlockDeserializer.TitleBlockText>> { [400] = [note] },
        });

        var options = new SheetComposeOptions
        {
            DrawPageFrame = false,
            ViewportImages = new Dictionary<int, SheetViewportImage>
                { [200] = new(new PdfRasterImage(1, 1, [20, 40, 60]), 20, 30, 40, 50) },
        };

        string content = Assert.Single(SheetComposer.Render(document, 100, options).Pages).Content;

        string glyphs = string.Concat("NO SCALE".Select(c => slanted.GlyphOf(c).ToString("X4")));
        var drawn = System.Text.RegularExpressions.Regex.Match(content,
            @"BT /F(\d+) 9\.5 Tf \S+ \S+ \S+ \S+ (\S+) (\S+) Tm <" + glyphs + "> Tj");
        Assert.True(drawn.Success, content);
        // F2 is the regular face of the document; the note takes a face of its own.
        Assert.NotEqual("2", drawn.Groups[1].Value);
        double width = "NO SCALE".Sum(c => slanted.AdvanceOf(slanted.GlyphOf(c))) * 9.5 / slanted.UnitsPerEm;
        double ascent = 9.5 * font.Ascent / font.UnitsPerEm;
        Assert.Equal(216 + 0.05 * 864 - width / 2, double.Parse(drawn.Groups[2].Value, CultureInfo.InvariantCulture), 2);
        Assert.Equal(216 - 0.003 * 864 - ascent, double.Parse(drawn.Groups[3].Value, CultureInfo.InvariantCulture), 2);
    }

    [SkippableFact]
    public void Render_SavedTitleNamesTheScaleTheDrawingWasFittedTo()
    {
        var font = PdfFonts.TryFind(out _) ?? throw new SkipException("An embedded PDF font is required.");
        var viewport = Viewport(700, 100, 400, 300, 300);
        viewport.ViewportLabelOrigin = [0.25, 0.25, 0];
        var label = new TfBlockDeserializer.TitleBlockLabel(0, 0, 0, 0, 1, 1, 0, 0.03, 0.3, 0, 0,
            (int)BuiltInParameter.VIEWPORT_SCALE, "", "");
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            // A 200 m wall is 2000 mm at the view's 1:100, wider than the 648 mm the sheet leaves for a drawing.
            Elements =
            [
                Sheet(100, "A101", "Plans"), TitleBlockType(300), TitleBlock(301, 100, 300),
                View(400, "Level 1", 500), Level(500, "Level 1"), Wall(600, 500, 0, 0, 200000, 0), viewport,
            ],
            ViewportTitles = new Dictionary<int, RevitFileInfo.ViewportTitle> { [700] = new(800, true, false, null) },
            ViewportTitleStyles = new Dictionary<int, RevitFileInfo.ViewportTitleStyle>
            {
                [800] = new([(label, 24, false)], [], [])
            },
        });
        var content = PlanPrinter.CollectLevel(document, 500, 400)!;
        double fitted = 100 * Math.Max((content.MaxX - content.MinX) / 100 / 648, (content.MaxY - content.MinY) / 100 / 584);
        int printed = (int)Math.Round(fitted);
        Assert.True(printed > 150, "The drawing must be reduced for the test to tell the scales apart.");
        string Glyphs(string text) => "<" + string.Concat(text.Select(c => font.GlyphOf(c).ToString("X4"))) + "> Tj";

        string pageContent = Assert.Single(SheetComposer.Render(document, 100).Pages).Content;

        Assert.Contains(Glyphs($" 1 : {printed}"), pageContent);
        Assert.DoesNotContain(Glyphs(" 1 : 100"), pageContent);
    }

    [SkippableTheory]
    [InlineData(0, 0)]
    [InlineData(0x400, 0.5)]
    [InlineData(0x800, 1)]
    public void Render_SavedTitleGrowsAWrappedNameUpwardFromABottomAnchor(int flags, double riseInPitches)
    {
        var font = PdfFonts.TryFind(out _) ?? throw new SkipException("An embedded PDF font is required.");
        const double lineFeet = 0.03;
        string Content(string name)
        {
            var viewport = Viewport(200, 100, 300, 50, 60);
            viewport.ViewportLabelOrigin = [0.25, 0.25, 0];
            var view = View(300, name, 0);
            view.Name = name;
            // The frame is narrower than "Alpha Beta" and wider than each word, so the name wraps in two lines.
            var label = new TfBlockDeserializer.TitleBlockLabel(0, 0, 0, 0, 1, 1, 0, lineFeet, 0.1, 0, flags,
                (int)BuiltInParameter.VIEWPORT_VIEW_NAME, "", "");
            var document = RvtDocument.FromInfo(new RevitFileInfo
            {
                Elements = [Sheet(100, "A101", "Plan"), viewport, view],
                ViewportTitles = new Dictionary<int, RevitFileInfo.ViewportTitle> { [200] = new(400, true, false, null) },
                ViewportTitleStyles = new Dictionary<int, RevitFileInfo.ViewportTitleStyle>
                    { [400] = new([(label, 24, true)], [], []) },
            });
            var options = new SheetComposeOptions
            {
                DrawPageFrame = false,
                ViewportImages = new Dictionary<int, SheetViewportImage>
                    { [200] = new(new PdfRasterImage(1, 1, [20, 40, 60]), 20, 30, 40, 50) },
            };
            return Assert.Single(SheetComposer.Render(document, 100, options).Pages).Content;
        }
        double BaselineOf(string content, string text)
        {
            string glyphs = string.Concat(text.Select(c => font.GlyphOf(c).ToString("X4", CultureInfo.InvariantCulture)));
            var match = System.Text.RegularExpressions.Regex.Match(content, @"BT /F2 24 Tf \S+ (\S+) Td <" + glyphs + "> Tj");
            Assert.True(match.Success, $"'{text}' is not drawn.");
            return double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        }

        double single = BaselineOf(Content("Alpha"), "Alpha");
        string wrapped = Content("Alpha Beta");
        double pitch = lineFeet * 864;

        Assert.Equal(pitch, BaselineOf(wrapped, "Alpha") - BaselineOf(wrapped, "Beta"), 2);
        Assert.Equal(single + riseInPitches * pitch, BaselineOf(wrapped, "Alpha"), 2);
    }

    private static string RenderSavedTitle(string name, double frameFeet, int flags, bool regularArial)
    {
        const int attribute = 77;
        var viewport = Viewport(200, 100, 300, 50, 60);
        viewport.ViewportLabelOrigin = [0.25, 0.25, 0];
        var view = View(300, name, 0);
        view.Name = name;
        var label = new TfBlockDeserializer.TitleBlockLabel(0, 0, 0, 0, 1, 1, 0, 0.03, frameFeet, attribute, flags,
            (int)BuiltInParameter.VIEWPORT_VIEW_NAME, "", "");
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [Sheet(100, "A101", "Plan"), viewport, view],
            ViewportTitles = new Dictionary<int, RevitFileInfo.ViewportTitle> { [200] = new(400, true, false, null) },
            ViewportTitleStyles = new Dictionary<int, RevitFileInfo.ViewportTitleStyle>
                { [400] = new([(label, 24, true)], [], []) },
            RegularArialSymbolLabelStyles = regularArial ? new HashSet<int> { attribute } : null,
        });
        var options = new SheetComposeOptions
        {
            DrawPageFrame = false,
            ViewportImages = new Dictionary<int, SheetViewportImage>
                { [200] = new(new PdfRasterImage(1, 1, [20, 40, 60]), 20, 30, 40, 50) },
        };
        return Assert.Single(SheetComposer.Render(document, 100, options).Pages).Content;
    }

    [SkippableTheory]
    [InlineData(0x80, true)]
    [InlineData(0x100, true)]
    [InlineData(0x80, false)]
    [InlineData(0x100, false)]
    public void Render_SavedTitleAlignsARegularArialNameByItsSystemLayoutWidth(int flags, bool regularArial)
    {
        const double millimetresPerPoint = 25.4 / 72;
        const string name = "Alpha";
        double size = 24 * millimetresPerPoint;
        if (PdfFonts.TryFind(out _) is not { } font
            || !string.Equals(font.Name, "Arial", StringComparison.OrdinalIgnoreCase)
            || !WindowsArialLayout.TryMeasureAtSize(name, size, out double layoutWidth, out _))
            throw new SkipException("Windows Arial metrics are required.");
        double glyphWidth = name.Sum(c => font.AdvanceOf(font.GlyphOf(c))) / (double)font.UnitsPerEm * size;
        Assert.True(Math.Abs(layoutWidth - glyphWidth) > 0.05, "The system layout is expected to differ from the glyph advances.");
        string glyphs = string.Concat(name.Select(c => font.GlyphOf(c).ToString("X4", CultureInfo.InvariantCulture)));
        double Left(int labelFlags)
        {
            var match = System.Text.RegularExpressions.Regex.Match(RenderSavedTitle(name, 0.5, labelFlags, regularArial),
                @"BT /F2 24 Tf (\S+) \S+ Td <" + glyphs + "> Tj");
            Assert.True(match.Success);
            return double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) * millimetresPerPoint;
        }

        // The anchor is where a left-aligned name starts. Revit sets a regular Arial name by its width in the system
        // layout, centred with a half-pixel inset; any other name by its glyph advances.
        double anchor = Left(0);
        double width = regularArial ? layoutWidth : glyphWidth;
        double expected = anchor - (flags == 0x80
            ? width / 2 + (regularArial ? WindowsArialLayout.HalfPixelMillimetres : 0) : width);
        Assert.Equal(expected, Left(flags), 2);
    }

    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void Render_SavedTitleWrapsARegularArialNameByItsSystemLayoutWidth(bool regularArial)
    {
        const double feet = 304.8;
        const string name = "Graphical Column Schedule";
        double size = 24 * 25.4 / 72;
        if (PdfFonts.TryFind(out _) is not { } font
            || !string.Equals(font.Name, "Arial", StringComparison.OrdinalIgnoreCase)
            || !WindowsArialLayout.TryMeasureAtSize(name, size, out double layoutWidth, out _))
            throw new SkipException("Windows Arial metrics are required.");
        double glyphWidth = name.Sum(c => font.AdvanceOf(font.GlyphOf(c))) / (double)font.UnitsPerEm * size;
        Assert.True(Math.Abs(layoutWidth - glyphWidth) > 0.05, "The system layout is expected to differ from the glyph advances.");
        string Glyphs(string text) => "<" + string.Concat(text.Select(c => font.GlyphOf(c).ToString("X4", CultureInfo.InvariantCulture))) + "> Tj";

        // The frame lies between the two widths, so only one way of measuring finds the name too wide for it.
        double frame = (layoutWidth + glyphWidth) / 2;
        string content = RenderSavedTitle(name, frame / feet, 0, regularArial);

        bool tooWide = (regularArial ? layoutWidth : glyphWidth) > frame;
        Assert.Equal(!tooWide, content.Contains(Glyphs(name), StringComparison.Ordinal));
        Assert.Equal(tooWide, content.Contains(Glyphs("Schedule"), StringComparison.Ordinal));
    }

    [SkippableTheory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void Render_SavedTitleLeavesTheScaleOutUnderA3DViewOnly(bool threeD, bool scaleNamed)
    {
        var font = PdfFonts.TryFind(out _) ?? throw new SkipException("An embedded PDF font is required.");
        var viewport = Viewport(200, 100, 300, 50, 60);
        viewport.ViewportLabelOrigin = [0.25, 0.25, 0];
        // The name of an analysis view must not decide it: the reference captions such a plan with its scale
        // and a 3D view with none.
        var view = View(300, "Lighting", 0);
        view.Name = "Lighting";
        if (threeD) view.NativeRootClassName = "DBView3d";
        var nameLabel = new TfBlockDeserializer.TitleBlockLabel(0, 0, 0, 0, 1, 1, 0, 0.03, 0.3, 0, 0,
            (int)BuiltInParameter.VIEWPORT_VIEW_NAME, "", "");
        var scaleLabel = nameLabel with { ParamId = (int)BuiltInParameter.VIEWPORT_SCALE, Oy = 0.1 };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [Sheet(100, "A101", "Plans"), viewport, view],
            ViewportTitles = new Dictionary<int, RevitFileInfo.ViewportTitle> { [200] = new(400, true, false, null) },
            ViewportTitleStyles = new Dictionary<int, RevitFileInfo.ViewportTitleStyle>
            {
                [400] = new([(nameLabel, 24, false), (scaleLabel, 24, false)], [], [])
            },
        });
        var options = new SheetComposeOptions
        {
            DrawPageFrame = false,
            ViewportImages = new Dictionary<int, SheetViewportImage>
                { [200] = new(new PdfRasterImage(1, 1, [20, 40, 60]), 20, 30, 40, 50) },
        };
        string Glyphs(string text) => "<" + string.Concat(text.Select(c => font.GlyphOf(c).ToString("X4"))) + "> Tj";

        string pageContent = Assert.Single(SheetComposer.Render(document, 100, options).Pages).Content;

        Assert.Contains(Glyphs("Lighting"), pageContent);
        Assert.Equal(scaleNamed, pageContent.Contains(Glyphs(" 1 : 100")));
    }

    /// <summary>The page of a sheet whose title block prints the sheet scale, with a plan at each of
    /// <paramref name="planScales"/> and a 3D view at each of <paramref name="threeDScales"/>.</summary>
    private static (string Content, PdfTrueTypeFont Font) SheetWithScaleLabel(int[] planScales, int[] threeDScales,
        string? undrawnViewClass = null)
    {
        var font = PdfFonts.TryFind(out _) ?? throw new SkipException("An embedded PDF font is required.");
        const int symbolId = 300, styleId = 9;
        var sheet = Sheet(100, "A101", "Plans");
        List<Element> elements = [sheet, TitleBlockType(symbolId), TitleBlock(301, sheet.Id, symbolId), Level(500, "Level 1"),
            Wall(600, 500, 0, 0, 5000, 0)];
        void Place(Element view, double x, double y, int scale)
        {
            view.Parameters.RemoveAll(p => p.Id == (int)BuiltInParameter.VIEW_SCALE);
            Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, scale);
            elements.Add(view);
            elements.Add(Viewport(view.Id + 300, sheet.Id, view.Id, x, y));
        }
        for (int i = 0; i < planScales.Length; i++)
        {
            var plan = View(400 + i, "Level " + (i + 1), 500);
            plan.Name = "Level " + (i + 1);
            Place(plan, 300 + 150 * i, 300, planScales[i]);
        }
        for (int i = 0; i < threeDScales.Length; i++)
        {
            var threeD = View(450 + i, "3D " + i, 0);
            threeD.Name = "3D " + i;
            threeD.NativeRootClassName = "DBView3d";
            threeD.HasSavedOrthographicProjection = true;
            threeD.OrthographicDisplay = new(7, true, false, 0);
            threeD.ViewCrop = new(1, 2, 10, [0, -1, 0], [1, 0, 0], [0, 0, -1], -100, -100, 100, 100, false);
            Place(threeD, 100 + 150 * i, 120, threeDScales[i]);
        }
        if (undrawnViewClass != null)
        {
            // A view that prints nothing: its stored scale names the sheet when no other view does.
            var undrawn = View(480, "Undrawn", 0);
            undrawn.Name = "Undrawn";
            undrawn.NativeRootClassName = undrawnViewClass;
            Place(undrawn, 100, 400, 1);
        }
        elements.Add(new Element
        {
            Id = 40, CategoryId = (int)BuiltInCategory.OST_StructuralFoundation,
            Geometry = new() { Faces = [new() { PlaneSurface = true, Normal = [0, 0, 1],
                OuterVertices = [[2, 0, 0], [4, 0, 0], [2, 1, 0]] }] },
        });
        var label = new TfBlockDeserializer.TitleBlockLabel(1, 1, 0, 0, 1, 1, 0, 0.03, 0.5, styleId, 0x100, -1007402, "", "");
        var document = Document([.. elements]);
        document.RawData.PlanViewRanges = Enumerable.Range(400, planScales.Length)
            .ToDictionary(id => id, _ => (new[] { 4.0 }, new[] { 500 }));
        document.RawData.TitleBlockLines = new Dictionary<int, IReadOnlyList<(double, double, double, double, int)>>
            { [symbolId] = [(0, 0, 1, 0, 0)] };
        document.RawData.TitleBlockLabels = new Dictionary<int, IReadOnlyList<TfBlockDeserializer.TitleBlockLabel>>
            { [symbolId] = [label] };
        return (Assert.Single(SheetComposer.Render(document, sheet.Id).Pages).Content, font);
    }

    private static string ScaleGlyphs(PdfTrueTypeFont font, params int[] scales) =>
        "<" + string.Concat(SheetComposer.TitleBlockScale(scales, CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru")
            .Select(c => font.GlyphOf(c).ToString("X4", CultureInfo.InvariantCulture))) + ">";

    // The title block names the scale of the viewports the sheet draws; a 3D view takes no part in it.
    [SkippableTheory]
    [InlineData(new[] { 100 }, new[] { 50 }, new[] { 100 })]
    [InlineData(new[] { 50 }, new[] { 100, 25 }, new[] { 50 })]
    [InlineData(new[] { 100, 50 }, new[] { 25 }, new[] { 100, 50 })]
    [InlineData(new[] { 100, 100 }, new int[0], new[] { 100 })]
    public void Render_TitleBlockScaleFollowsThePlansAndNotThe3DViews(int[] planScales, int[] threeDScales, int[] shown)
    {
        var (content, font) = SheetWithScaleLabel(planScales, threeDScales);

        Assert.Contains(ScaleGlyphs(font, shown), content);
        foreach (int scale in planScales.Concat(threeDScales).Distinct().Where(scale => !shown.Contains(scale)))
            Assert.DoesNotContain(ScaleGlyphs(font, scale), content);
    }

    // A schedule has no scale, though the file stores 1 for it: a sheet of schedules leaves the field empty. Any other
    // view that draws nothing still names its stored scale.
    [SkippableTheory]
    [InlineData("DBViewSchedule", false)]
    [InlineData("DBViewLegend", true)]
    public void Render_TitleBlockScaleIgnoresTheStoredScaleOfASchedule(string viewClass, bool scaleShown)
    {
        var (content, font) = SheetWithScaleLabel([], [], viewClass);

        Assert.Equal(scaleShown, content.Contains(ScaleGlyphs(font, 1)));
    }

    [SkippableTheory]
    [InlineData(0x100, 1, true, false)]
    [InlineData(0x80, 0.5, true, false)]
    [InlineData(0x80, 0.5, false, false)]
    [InlineData(0x100, 1, false, false)]
    [InlineData(0x100, 1, true, true)]
    [InlineData(0x100, 1, false, true)]
    public void Render_SavedTitleBlockLabelsUseArialLayoutForRegularArialStyles(
        int alignment, double widthFactor, bool regularArial, bool closeToWrapLimit)
    {
        const double size = 20 * 25.4 / 72;
        const double heightFeet = 0.03;
        const int symbolId = 300, styleId = 9;
        string text = closeToWrapLimit ? "WWWW WWWW" : "WWWWWWWW";
        string firstLine = closeToWrapLimit && regularArial ? "WWWW" : text;
        var font = PdfFonts.TryFind(out _);
        if (!string.Equals(font?.Name, "Arial", StringComparison.OrdinalIgnoreCase) || font == null
            || !WindowsArialLayout.TryMeasureAtSize(text, size, out double fullLayoutWidth, out _)
            || !WindowsArialLayout.TryMeasureAtSize(firstLine, size, out double layoutWidth, out double layoutAscent))
            throw new SkipException("Windows Arial layout and the embedded Arial font are required.");

        var sheet = Sheet(100, text, "Test");
        double FontWidth(string value) => value.Sum(c => font.AdvanceOf(font.GlyphOf(c))) * size / font.UnitsPerEm;
        double frameWidth = closeToWrapLimit ? (fullLayoutWidth + FontWidth(text)) / 2 / FeetToMillimetres : 0.5;
        var label = new TfBlockDeserializer.TitleBlockLabel(1, 1, 0, 0, 1, 1, 0, heightFeet, frameWidth,
            styleId, 0x200 | alignment, (int)BuiltInParameter.SHEET_NUMBER, "", "", Wrap: closeToWrapLimit);
        var document = Document(sheet, TitleBlockType(symbolId), TitleBlock(301, sheet.Id, symbolId));
        document.RawData.TitleBlockLines = new Dictionary<int, IReadOnlyList<(double, double, double, double, int)>>
            { [symbolId] = [(0, 0, 1, 0, 0)] };
        document.RawData.TitleBlockLabels = new Dictionary<int, IReadOnlyList<TfBlockDeserializer.TitleBlockLabel>>
            { [symbolId] = [label] };
        document.RawData.TitleBlockCapHeightsFeet = new Dictionary<int, double>
            { [styleId] = size * font.CapHeight / font.UnitsPerEm / FeetToMillimetres };
        if (regularArial) document.RawData.RegularArialSymbolLabelStyles = new HashSet<int> { styleId };

        double width = regularArial ? layoutWidth : FontWidth(firstLine);
        double ascent = regularArial ? layoutAscent : font.Ascent * size / font.UnitsPerEm;
        double x = (FeetToMillimetres - width * widthFactor) * 72 / 25.4;
        if (regularArial && alignment == 0x80) x -= 0.5 * 72 / 384;
        double y = (FeetToMillimetres - ascent) * 72 / 25.4;
        string content = Assert.Single(SheetComposer.Render(document, sheet.Id).Pages).Content;
        string glyphs = string.Concat(firstLine.Select(c => font.GlyphOf(c).ToString("X4", CultureInfo.InvariantCulture)));
        Assert.Contains(FormattableString.Invariant($"BT /F2 20 Tf {x:0.####} {y:0.####} Td <{glyphs}>"), content);
        if (firstLine != text)
            Assert.Contains(FormattableString.Invariant(
                $"BT /F2 20 Tf {x:0.####} {y - heightFeet * 864:0.####} Td <{glyphs}>"), content);
    }

    [Fact]
    public void Render_DrawsTheSuppliedImageOnItsViewport()
    {
        var image = new PdfRasterImage(1, 1, [20, 40, 60]);
        var document = Document(Sheet(100, "A101", "Site"), Sheet(101, "A102", "Plans"),
            Viewport(200, 100, 300, 50, 60), View(300, "Analysis", 0));
        var options = new SheetComposeOptions
        {
            ViewportImages = new Dictionary<int, SheetViewportImage> { [200] = new(image, 20, 30, 40, 50) },
        };

        var pages = SheetComposer.RenderSheets(document, [100, 101], options).Pages;

        Assert.Same(image, Assert.Single(pages[0].Images));
        Assert.Empty(pages[1].Images);
        Assert.Throws<ArgumentException>(() => SheetComposer.RenderSheets(document, [101], options));
    }

    private static RvtDocument TwoSheetsWithViewports() => Document(
        Sheet(100, "A101", "Plans"), Sheet(101, "A102", "Sections"),
        Viewport(200, 100, 300, 50, 60), Viewport(201, 101, 300, 50, 60), View(300, "Analysis", 0));

    private static readonly PdfRasterImage SuppliedImage = new(1, 1, [20, 40, 60]);

    [Fact]
    public void ViewportImageProblem_AcceptsAnImageForAViewportOfTheSelectedSheets()
    {
        var document = TwoSheetsWithViewports();
        var images = new Dictionary<int, SheetViewportImage> { [200] = new(SuppliedImage, 20, 30, 40, 50) };

        Assert.Null(SheetComposer.ViewportImageProblem(document, [100], images));
        Assert.Null(SheetComposer.ViewportImageProblem(document, [100], null));
        Assert.Null(SheetComposer.ViewportImageProblem(document, [100, 101], images));
    }

    [Theory]
    [InlineData(999)]
    [InlineData(300)]
    [InlineData(201)]
    public void RenderSheets_RefusesAnImageForAnElementThatIsNotAViewportOfTheSelectedSheets(int id)
    {
        var document = TwoSheetsWithViewports();
        var options = new SheetComposeOptions
        {
            ViewportImages = new Dictionary<int, SheetViewportImage> { [id] = new(SuppliedImage, 20, 30, 40, 50) },
        };

        var exception = Assert.Throws<ArgumentException>(() => SheetComposer.RenderSheets(document, [100], options));

        Assert.Equal("options", exception.ParamName);
        Assert.Contains($"Element {id} is not a viewport on the selected sheets.", exception.Message);
    }

    [Fact]
    public void RenderSheets_RefusesAnImageForAnElementOfTheSheetThatPlacesNoView()
    {
        // The element belongs to the selected sheet, but it is not a viewport: it places no view.
        var document = Document(Sheet(100, "A101", "Plans"),
            new Element { Id = 210, CategoryId = (int)BuiltInCategory.OST_Viewports, SerializedOwnerDbViewId = 100 });
        var options = new SheetComposeOptions
        {
            ViewportImages = new Dictionary<int, SheetViewportImage> { [210] = new(SuppliedImage, 20, 30, 40, 50) },
        };

        var exception = Assert.Throws<ArgumentException>(() => SheetComposer.RenderSheets(document, [100], options));

        Assert.Contains("Element 210 is not a viewport on the selected sheets.", exception.Message);
    }

    [Fact]
    public void RenderSheets_RefusesAViewportWithoutAnImage()
    {
        var document = TwoSheetsWithViewports();
        foreach (var entry in new SheetViewportImage?[] { null, new(null!, 20, 30, 40, 50) })
        {
            var options = new SheetComposeOptions
            {
                ViewportImages = new Dictionary<int, SheetViewportImage> { [200] = entry! },
            };

            var exception = Assert.Throws<ArgumentException>(() => SheetComposer.RenderSheets(document, [100], options));

            Assert.Contains("Viewport 200 has no image.", exception.Message);
        }
    }

    [Theory]
    [InlineData(double.NaN, 30, 40, 50)]
    [InlineData(20, double.PositiveInfinity, 40, 50)]
    [InlineData(20, 30, 0, 50)]
    [InlineData(20, 30, -40, 50)]
    [InlineData(20, 30, double.NaN, 50)]
    [InlineData(20, 30, 40, 0)]
    [InlineData(20, 30, 40, -50)]
    [InlineData(20, 30, 40, double.PositiveInfinity)]
    public void RenderSheets_RefusesAnImageWithBoundsThatCannotBeDrawn(double x, double y, double width, double height)
    {
        var document = TwoSheetsWithViewports();
        var options = new SheetComposeOptions
        {
            ViewportImages = new Dictionary<int, SheetViewportImage> { [200] = new(SuppliedImage, x, y, width, height) },
        };

        var exception = Assert.Throws<ArgumentException>(() => SheetComposer.RenderSheets(document, [100], options));

        Assert.Contains("Viewport 200 needs finite image bounds with a positive width and height.", exception.Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Render_RejectsInvalidViewportImages(int invalid)
    {
        var document = Document(Sheet(100, "A101", "Site"),
            Viewport(200, 100, 300, 50, 60), View(300, "Analysis", 0));
        var valid = new SheetViewportImage(new PdfRasterImage(1, 1, [20, 40, 60]), 20, 30, 40, 50);
        var image = invalid switch
        {
            0 => null!,
            1 => valid with { Image = null! },
            2 => valid with { X = double.NaN },
            _ => valid with { Height = 0 },
        };
        var options = new SheetComposeOptions
        {
            ViewportImages = new Dictionary<int, SheetViewportImage> { [200] = image },
        };

        Assert.Throws<ArgumentException>(() => SheetComposer.Render(document, 100, options));
    }

    [SkippableTheory]
    [InlineData("en-US", 2, 0)]
    [InlineData("ru-RU", 1, 1)]
    public void Render_LocalizesEvaluatedScheduleBooleansAndKeepsLiteralText(string culture, int englishCopies, int russianCopies)
    {
        if (PdfFonts.TryFind(out _) is not { } font || font.GlyphOf('Н') == 0)
            throw new SkipException("A PDF font that supports Cyrillic is required.");
        var document = Document(Sheet(100, "A100", "Test schedules"), TitleBlockType(300), TitleBlock(301, 100, 300),
            new Element { Id = 200, CategoryId = (int)BuiltInCategory.OST_ScheduleGraphics, SerializedOwnerDbViewId = 100 });
        document.RawData.ScheduleInstances = new Dictionary<int, (int, double, double)> { [200] = (210, 0.4, 1.4) };
        document.RawData.ScheduleTables = new Dictionary<int, TfBlockDeserializer.ScheduleTableDef>
        {
            [210] = new([("Status", 0.3), ("Comment", 0.6)], (int)BuiltInCategory.OST_GenericModel,
                false, false, true, true, 0, 0, 0, [], [new([], 0, 2)], 0),
        };
        document.RawData.EvaluatedScheduleRows = new Dictionary<int, List<List<RevitFileInfo.ScheduleCellValue>>>
        {
            [210] = [[new("", false), new("No")], [new("", true), new("Yes")]],
        };

        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
            var page = Assert.Single(SheetComposer.Render(document, 100).Pages);

            Assert.Equal(englishCopies, Count("No"));
            Assert.Equal(englishCopies, Count("Yes"));
            Assert.Equal(russianCopies, Count("Нет"));
            Assert.Equal(russianCopies, Count("Да"));

            int Count(string text)
            {
                string glyphs = string.Concat(text.Select(c => font.GlyphOf(c).ToString("X4", CultureInfo.InvariantCulture)));
                return page.Content.Split('\n').Count(line => line.EndsWith($"<{glyphs}> Tj ET", StringComparison.Ordinal));
            }
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Fact]
    public void Render_UsesSavedCameraAndModelBoundsForAnalysis()
    {
        var view = View(300, "Solar Analysis", 0);
        view.Name = "Solar Analysis";
        view.SerializedOwnElementClassId = 986;
        view.ViewCrop = new(0, 0, 10, [0, 1, 0], [-1, 0, 0], [0, 0, -1], -100, -100, 100, 100, false);
        view.OrthographicModelBounds = new([0, 0, 0], [[1, 0, 0], [0, 1, 0], [0, 0, 1]],
            [3, 0, 4, 0, 4, 0], [true, true, true, true, true, true]);
        var viewport = Viewport(200, 100, 300, 50, 60);
        viewport.ViewportScale = 200;
        var foreground = new GeoFace
        {
            Normal = [0, 0, 1], RenderStyleId = 501,
            OuterVertices = [[0, 0, 2], [4, 0, 2], [4, 4, 2], [0, 4, 2]],
            InnerVertices = [[[1, 1, 2], [1, 2, 2], [2, 2, 2], [2, 1, 2]]],
        };
        var background = new GeoFace
        {
            Normal = [0, 0, 1], RenderStyleId = 502,
            OuterVertices = [[0, 0, 1], [4, 0, 1], [4, 4, 1], [0, 4, 1]],
        };
        var model = new Element
        {
            Id = 400,
            CategoryId = (int)BuiltInCategory.OST_Roofs,
            Geometry = new() { Faces = [foreground, background] },
        };
        var red = new Element { Id = 501 };
        Add(red, BuiltInParameter.MATERIAL_PARAM_COLOR, StorageType.Integer, 0x0000ff);
        var blue = new Element { Id = 502 };
        Add(blue, BuiltInParameter.MATERIAL_PARAM_COLOR, StorageType.Integer, 0xff0000);
        var document = Document(Sheet(100, "A101", "Site"), viewport, view, model, red, blue);

        var page = Assert.Single(SheetComposer.Render(document, 100).Pages);
        var image = Assert.IsType<PdfRasterImage>(Assert.Single(page.Images));
        Assert.True(image.TransparentWhite);
        Assert.Equal(35, image.Width);
        Assert.Equal(26, image.Height);
        Assert.Equal(new byte[] { 255, 0, 0 }, image.Rgb[..3]);
        int hole = 3 * (13 * image.Width + 13);
        Assert.Equal(new byte[] { 0, 0, 255 }, image.Rgb[hole..(hole + 3)]);

        var supplied = new PdfRasterImage(1, 1, [20, 40, 60]);
        var options = new SheetComposeOptions
        {
            ViewportImages = new Dictionary<int, SheetViewportImage> { [200] = new(supplied, 20, 30, 40, 50) },
        };
        var withOverride = Assert.Single(SheetComposer.Render(document, 100, options).Pages);
        Assert.Same(supplied, Assert.Single(withOverride.Images));
    }

    [Fact]
    public void ShadedViewport_CompositesIntersectingPanesInPixelDepthOrder()
    {
        var view = View(300, "Solar Analysis", 0);
        view.ViewCrop = new(0, 0, 10, [1, 0, 0], [0, 1, 0], [0, 0, -1], -100, -100, 100, 100, false);
        view.OrthographicModelBounds = new([0, 0, 0], [[1, 0, 0], [0, 1, 0], [0, 0, 1]],
            [2, -2, 1, -1, 6, -2], [true, true, true, true, true, true]);
        GeoFace Surface(int material, double left, double right, double height, double slope) => new()
        {
            RenderStyleId = material,
            Normal = [-slope, 0, 1],
            OuterVertices = [[left, -1, height + slope * left], [right, -1, height + slope * right],
                [right, 1, height + slope * right], [left, 1, height + slope * left]],
        };
        var redPane = Surface(501, -2, 2, 2, -1);
        redPane.InnerVertices =
        [
            [[-1.5, 0.2, 3.5], [-0.5, 0.2, 2.5], [-0.5, 0.8, 2.5], [-1.5, 0.8, 3.5]],
        ];
        var model = new Element
        {
            Id = 400,
            CategoryId = (int)BuiltInCategory.OST_Windows,
            Geometry = new()
            {
                Faces = [Surface(502, -2, 2, 2, 1), Surface(503, -2, 2, -1, 0),
                    Surface(504, 1.45, 2, 5, 0), redPane, Surface(505, -2, 2, 6, 0)],
            },
        };
        var red = new Element { Id = 501, SerializedMaterialTransparency = 0.5, SerializedMaterialUsesRenderAppearance = false };
        var green = new Element { Id = 504, SerializedMaterialTransparency = 0.75, SerializedMaterialUsesRenderAppearance = true };
        var blue = new Element { Id = 502 };
        var black = new Element { Id = 503 };
        var clear = new Element { Id = 505 };
        Add(red, BuiltInParameter.MATERIAL_PARAM_COLOR, StorageType.Integer, 0x0000ff);
        Add(blue, BuiltInParameter.MATERIAL_PARAM_COLOR, StorageType.Integer, 0xff0000);
        Add(blue, BuiltInParameter.MATERIAL_PARAM_TRANSPARENCY, StorageType.Integer, 50);
        Add(green, BuiltInParameter.MATERIAL_PARAM_COLOR, StorageType.Integer, 0x00ff00);
        Add(black, BuiltInParameter.MATERIAL_PARAM_COLOR, StorageType.Integer, 0);
        Add(clear, BuiltInParameter.MATERIAL_PARAM_TRANSPARENCY, StorageType.Integer, 100);
        var document = Document(view, model, red, green, blue, black, clear);
        var page = new PdfDocument().AddPage(new PdfPageSize(200, 200));

        ShadedViewport.Render(page, document, view, 100, 100, 200);

        var image = Assert.IsType<PdfRasterImage>(Assert.Single(page.Images));
        Assert.Equal(new byte[] { 128, 0, 64 }, Pixel(image.Width / 4, image.Height / 2));
        Assert.Equal(new byte[] { 64, 0, 128 }, Pixel(3 * image.Width / 4, image.Height / 2));
        Assert.Equal(new byte[] { 0, 0, 128 }, Pixel(image.Width / 4, image.Height / 4));
        Assert.Equal(new byte[] { 0, 255, 0 }, Pixel(image.Width - 1, image.Height / 2));

        byte[] Pixel(int x, int y)
        {
            int i = 3 * (y * image.Width + x);
            return image.Rgb[i..(i + 3)];
        }
    }

    [Theory]
    [InlineData(true, 128)]
    [InlineData(false, 255)]
    public void ShadedViewport_UsesResolvedCurtainPanelsInPlaceOfTheHost(bool complete, byte expected)
    {
        var view = View(300, "Solar Analysis", 0);
        view.ViewCrop = new(0, 0, 10, [1, 0, 0], [0, 1, 0], [0, 0, -1], -100, -100, 100, 100, false);
        view.OrthographicModelBounds = new([0, 0, 0], [[1, 0, 0], [0, 1, 0], [0, 0, 1]],
            [5, -5, 5, -5, 5, -5], [true, true, true, true, true, true]);
        var glass = new Element { Id = 501, SerializedMaterialTransparency = 0.5 };
        Add(glass, BuiltInParameter.MATERIAL_PARAM_COLOR, StorageType.Integer, 0);
        var backing = new Element { Id = 502 };
        Add(backing, BuiltInParameter.MATERIAL_PARAM_COLOR, StorageType.Integer, 0x0000ff);
        var curtainType = new Element { Id = 503, SerializedOwnElementClassId = 2559 };
        GeoFace Face(int material, double height) => new()
        {
            RenderStyleId = material,
            Normal = [0, 0, 1],
            OuterVertices = [[-2, -2, height], [2, -2, height], [2, 2, height], [-2, 2, height]],
        };
        var panel = new Element
        {
            Id = 401, CategoryId = (int)BuiltInCategory.OST_CurtainWallPanels, SerializedHostId = 400,
            Geometry = new() { Faces = [Face(glass.Id, 1)] },
        };
        var curtain = new Element
        {
            Id = 400, CategoryId = (int)BuiltInCategory.OST_Walls, TypeId = curtainType.Id,
            SerializedCurtainPanelOrder = complete ? [panel.Id] : [panel.Id, 402],
            Geometry = new() { Faces = [Face(backing.Id, 2)] },
        };
        var document = Document(view, curtain, panel, curtainType, glass, backing);
        var page = new PdfDocument().AddPage(new PdfPageSize(200, 200));

        Assert.NotNull(ShadedViewport.Render(page, document, view, 100, 100, 100));

        var image = Assert.IsType<PdfRasterImage>(Assert.Single(page.Images));
        int center = 3 * (image.Width * (image.Height / 2) + image.Width / 2);
        Assert.Equal(expected, image.Rgb[center]);
        Assert.Equal(complete ? expected : (byte)0, image.Rgb[center + 1]);
    }

    // 0x8204 is what remains of a face after a cut, an earlier state of its solid.
    [Theory]
    [InlineData(null, true)]
    [InlineData(0x88204u, true)]
    [InlineData(0x8204u, false)]
    public void ShadedViewport_LeavesOutAFaceThatIsAnEarlierStateOfItsSolid(uint? flags, bool drawn)
    {
        var view = View(300, "Solar Analysis", 0);
        view.ViewCrop = new(0, 0, 10, [1, 0, 0], [0, 1, 0], [0, 0, -1], -100, -100, 100, 100, false);
        view.OrthographicModelBounds = new([0, 0, 0], [[1, 0, 0], [0, 1, 0], [0, 0, 1]],
            [5, -5, 5, -5, 5, -5], [true, true, true, true, true, true]);
        var red = new Element { Id = 502 };
        Add(red, BuiltInParameter.MATERIAL_PARAM_COLOR, StorageType.Integer, 0x0000ff);
        var slab = new Element
        {
            Id = 400, CategoryId = (int)BuiltInCategory.OST_Walls,
            Geometry = new()
            {
                Faces =
                [
                    new GeoFace
                    {
                        RenderStyleId = red.Id, GInfoFlags = flags, Normal = [0, 0, 1],
                        OuterVertices = [[-2, -2, 2], [2, -2, 2], [2, 2, 2], [-2, 2, 2]],
                    },
                ],
            },
        };
        var page = new PdfDocument().AddPage(new PdfPageSize(200, 200));

        ShadedViewport.Render(page, Document(view, slab, red), view, 100, 100, 100);

        bool painted = page.Images.OfType<PdfRasterImage>().Any(image =>
        {
            int center = 3 * (image.Width * (image.Height / 2) + image.Width / 2);
            return image.Rgb[center] == 255 && image.Rgb[center + 1] == 0;
        });
        Assert.Equal(drawn, painted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ShadedViewport_CompositesShapeBarThroughTheElementOverrideUnlessTheViewWantsSolid(bool solid)
    {
        var view = View(300, "Foundation", 0);
        view.ViewCrop = new(0, 0, 10, [1, 0, 0], [0, 1, 0], [0, 0, -1], -100, -100, 100, 100, false);
        view.HasSavedOrthographicProjection = true;
        int category = (int)BuiltInCategory.OST_StructuralFoundation;
        view.OrthographicDisplay = new(7, false, false, 0)
        {
            ElementTransparency = new Dictionary<int, int> { [400] = 40 },
            CategoryTransparency = new Dictionary<int, int> { [category] = 80 },
        };
        var concrete = new Element
        {
            Id = 400, CategoryId = category,
            Geometry = new() { Faces = [new() { Normal = [0, 0, 1], RenderStyleId = 501,
                OuterVertices = [[-2, -2, 2], [2, -2, 2], [2, 2, 2], [-2, 2, 2]] }] },
        };
        var material = new Element { Id = 501 };
        Add(material, BuiltInParameter.MATERIAL_PARAM_COLOR, StorageType.Integer, 0x0000ff);
        var rebar = new Element
        {
            Id = 401, CategoryId = (int)BuiltInCategory.OST_Rebar,
            RebarBars = new(810, 0, null, [[new RebarSegment(false, [-2, 0, 1], [1, 0, 0], [], 0, 0, 4)]], ShapeId: 811)
            {
                ViewVisibility = new(solid ? new HashSet<int> { view.Id } : new HashSet<int>(), new HashSet<int>()),
            }
        };
        var page = new PdfDocument().AddPage(new PdfPageSize(200, 200));
        ShadedViewport.Render(page, Document(view, concrete, material, rebar), view, 100, 100, 100);

        var image = Assert.IsType<PdfRasterImage>(Assert.Single(page.Images));
        Assert.Equal(new byte[] { 255, 102, 102 }, Pixel(image.Height / 4));
        Assert.Equal(solid ? new byte[] { 255, 102, 102 } : new byte[] { 153, 0, 0 }, Pixel(image.Height / 2));

        byte[] Pixel(int row)
        {
            int start = 3 * (row * image.Width + image.Width / 2);
            return image.Rgb[start..(start + 3)];
        }
    }

    [Fact]
    public void ShadedViewport_PrintsModelPatternsAndSavedEdgesOnlyWhereTheirFaceIsVisible()
    {
        var view = View(300, "Solar Analysis", 0);
        view.ViewCrop = new(0, 0, 10, [1, 0, 0], [0, 1, 0], [0, 0, -1], -100, -100, 100, 100, false);
        view.OrthographicModelBounds = new([0, 0, 0], [[1, 0, 0], [0, 1, 0], [0, 0, 1]],
            [2, -1, 2, -2, 5, 0], [true, true, true, true, true, true]);
        view.SolarStudy = new([-2, -2, 0, 2, 2, 3], 150, 0, 0, 0, 0, 0, 0,
            ShowSurfacePatterns: true, ShowEdges: true);
        List<double[]> loop = [[-2, -2, 1], [2, -2, 1], [2, 2, 1], [-2, 2, 1]];
        var roof = new GeoFace
        {
            Normal = [0, 0, 1], OuterVertices = loop, SourceLoops = [loop], PlaneSurface = true,
            ModelPattern = new(501, [0, 0, 1], [1, 0, 0], [0, 1, 0]),
        };
        var cover = new GeoFace
        {
            Normal = [0, 0, 1], RenderStyleId = 502,
            OuterVertices = [[0.6, -0.5, 2], [1.4, -0.5, 2], [1.4, 0.5, 2], [0.6, 0.5, 2]],
        };
        var red = new Element { Id = 502 };
        Add(red, BuiltInParameter.MATERIAL_PARAM_COLOR, StorageType.Integer, 0x0000ff);
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [view, red, new Element
            {
                Id = 400, CategoryId = (int)BuiltInCategory.OST_Roofs, Geometry = new() { Faces = [roof, cover] },
            }],
            FillPatterns = new Dictionary<int, (string Name, IReadOnlyList<TfBlockDeserializer.PatternGrid> Grids)>
            {
                [501] = ("Seam", [new(0, 0, 0, 0, 1, [], 1, 0)]),
            },
        });
        var page = new PdfDocument().AddPage(new PdfPageSize(200, 200));
        ShadedViewport.Render(page, document, view, 100, 100, 100);
        var image = Assert.IsType<PdfRasterImage>(Assert.Single(page.Images));

        byte Red(int x, int y) => image.Rgb[3 * (y * image.Width + x)];
        Assert.True(Red(image.Width / 3, image.Height / 2) < 192);
        Assert.Equal((byte)255, Red(2 * image.Width / 3, image.Height / 2));
        Assert.Equal((byte)192, Red(0, 3 * image.Height / 8));
        Assert.True(Red(image.Width - 1, 3 * image.Height / 8) < 192);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ShadedViewport_StrokesTheSlabEdgeAtTheSolarSectionBox(bool showEdges)
    {
        var view = View(300, "Solar Analysis", 0);
        view.ViewCrop = new(0, 0, 10, [1, 0, 0], [0, 1, 0], [0, 0, -1], -100, -100, 100, 100, false);
        view.OrthographicModelBounds = new([0, 0, 0], [[1, 0, 0], [0, 1, 0], [0, 0, 1]],
            [3, -1, 3, -3, 5, 0], [true, true, true, true, true, true]);
        view.SolarStudy = new([-2, -2, 0, 2, 2, 3], 150, 0, 0, 0, 0, 0, 0, ShowEdges: showEdges);
        List<double[]> outline = [[-2, -2, 1], [2, -2, 1], [2, 2, 1], [-2, 2, 1]];
        var slab = new Element
        {
            Id = 400,
            CategoryId = (int)BuiltInCategory.OST_Floors,
            Geometry = new()
            {
                Faces = [new GeoFace
                {
                    Normal = [0, 0, 1], OuterVertices = outline, SourceLoops = [outline], PlaneSurface = true,
                }],
            },
        };
        var page = new PdfDocument().AddPage(new PdfPageSize(200, 200));
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [view, slab],
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
            {
                [51] = (slab.CategoryId!.Value, -1, 1, 1, 0x0000ff, -1),
                [52] = (slab.CategoryId.Value, -1, 2, 1, 0xff0000, -1),
            },
            PenWidthTable = (new Dictionary<int, double[]> { [100] = [1d / 864] }, []),
        });
        var frame = ShadedViewport.Render(page, document, view, 100, 100, 100)!.Value;
        var image = Assert.IsType<PdfRasterImage>(Assert.Single(page.Images));

        (byte Red, byte Blue) Color(int x)
        {
            int index = 3 * ((image.Height / 2) * image.Width + x);
            return (image.Rgb[index], image.Rgb[index + 2]);
        }
        var projectedEdge = Color(image.Width - 1);
        var cutEdge = Color(0);
        Assert.Equal(3 * FeetToMillimetres / 100, frame.Width, 8);
        Assert.Equal(((byte)192, (byte)192), Color(image.Width / 2));
        Assert.True(showEdges == (projectedEdge.Red > projectedEdge.Blue), $"Projection edge {projectedEdge}");
        Assert.True(showEdges == (cutEdge.Blue > cutEdge.Red), $"Cut edge {cutEdge}");
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void ShadedViewport_StrokesTheEdgesTheSectionBoxMakesInASavedView(bool categoryHasCutStyle, bool notched)
    {
        var view = View(300, "Section box", 0);
        view.ViewCrop = new(0, 0, 10, [1, 0, 0], [0, 1, 0], [0, 0, -1], -100, -100, 100, 100, false);
        // The box keeps x from -1 to 3, so it cuts the left part of the face.
        view.OrthographicModelBounds = new([0, 0, 0], [[1, 0, 0], [0, 1, 0], [0, 0, 1]],
            [3, -1, 3, -3, 5, 0], [true, true, true, true, true, true]);
        view.OrthographicDisplay = new(4, true, false, 0);
        view.HasSavedOrthographicProjection = true;
        // Either an opening inside the face or a notch in its side, both reaching across the cut.
        List<double[]> outline = [[-2, -2, 1], [2, -2, 1], [2, 2, 1], [-2, 2, 1]];
        if (notched) outline.AddRange([[-2, 0.5, 1], [0, 0.5, 1], [0, -0.5, 1], [-2, -0.5, 1]]);
        List<double[]> opening = [[-1.5, -0.5, 1], [-1.5, 0.5, 1], [0, 0.5, 1], [0, -0.5, 1]];
        var element = new Element
        {
            Id = 400,
            CategoryId = (int)BuiltInCategory.OST_Floors,
            Geometry = new()
            {
                Faces = [new GeoFace
                {
                    Normal = [0, 0, 1], OuterVertices = outline, InnerVertices = notched ? null : [opening],
                    PlaneSurface = true,
                }],
            },
        };
        var styles = new Dictionary<int, (int, int, int, int, int, int)>
        {
            [51] = (element.CategoryId!.Value, -1, 1, 1, 0x0000ff, -1),
        };
        if (categoryHasCutStyle) styles[52] = (element.CategoryId.Value, -1, 2, 1, 0xff0000, -1);
        var page = new PdfDocument().AddPage(new PdfPageSize(200, 200));
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [view, element],
            GraphicsStylePens = styles,
            PenWidthTable = (new Dictionary<int, double[]> { [100] = [1d / 864] }, []),
        });
        var frame = ShadedViewport.Render(page, document, view, 100, 100, 100)!.Value;
        var image = Assert.IsType<PdfRasterImage>(Assert.Single(page.Images));

        (byte Red, byte Blue) At(double x, double y)
        {
            int column = (int)((100 + x * FeetToMillimetres / 100 - frame.X) / frame.Width * image.Width);
            int row = (int)((frame.Y + frame.Height - (100 + y * FeetToMillimetres / 100)) / frame.Height * image.Height);
            int index = 3 * (row * image.Width + column);
            return (image.Rgb[index], image.Rgb[index + 2]);
        }
        // The half of the line that lies on the face and the half beyond it, in the cut pen where there is one.
        foreach (double x in new[] { -0.97, -1.03 })
        {
            var edge = At(x, 1.5);
            Assert.True(categoryHasCutStyle ? edge.Blue > edge.Red : edge.Red > edge.Blue, $"Cut edge at {x}: {edge}");
        }
        // The box also crosses the opening or the notch, where there is no face to cut.
        Assert.Equal(((byte)255, (byte)255), At(-1, 0));
    }

    [Theory]
    [InlineData(BuiltInCategory.OST_RailingTopRail, null, false, false, false)]
    [InlineData(BuiltInCategory.OST_RailingTopRail, null, true, false, true)]
    [InlineData(BuiltInCategory.OST_RailingTopRail, null, true, true, false)]
    [InlineData(BuiltInCategory.OST_Windows, BuiltInCategory.OST_Roofs, false, false, false)]
    [InlineData(BuiltInCategory.OST_Windows, BuiltInCategory.OST_Roofs, true, false, true)]
    [InlineData(BuiltInCategory.OST_Windows, BuiltInCategory.OST_Roofs, true, true, false)]
    [InlineData(BuiltInCategory.OST_Windows, BuiltInCategory.OST_Walls, true, false, false)]
    public void ShadedViewport_DepthTestsSolarProjectionEdges(BuiltInCategory category, BuiltInCategory? hostCategory,
        bool showEdges, bool covered, bool expectedInk)
    {
        var view = View(300, "Solar Analysis", 0);
        view.ViewCrop = new(0, 0, 10, [1, 0, 0], [0, 1, 0], [0, 0, -1], -100, -100, 100, 100, false);
        view.OrthographicModelBounds = new([0, 0, 0], [[1, 0, 0], [0, 1, 0], [0, 0, 1]],
            [3, -3, 3, -3, 5, 0], [true, true, true, true, true, true]);
        view.SolarStudy = new([-2, -2, 0, 2, 2, 3], 150, 0, 0, 0, 0, 0, 0, ShowEdges: showEdges);
        var outline = new Element
        {
            Id = 400,
            CategoryId = (int)category,
            SerializedHostId = hostCategory.HasValue ? 450 : null,
            Geometry = new()
            {
                Faces = [new() { Normal = [0, 0, 1], OuterVertices = [[-2, -0.1, 1], [2, -0.1, 1],
                    [2, 0.1, 1], [-2, 0.1, 1]], PlaneSurface = true }],
            },
        };
        var blocker = new Element
        {
            Id = 500,
            CategoryId = (int)BuiltInCategory.OST_Floors,
            Geometry = new()
            {
                Faces = [new() { Normal = [0, 0, 1], OuterVertices = [[-2.5, -1, 2], [2.5, -1, 2],
                    [2.5, 1, 2], [-2.5, 1, 2]], PlaneSurface = true }],
            },
        };
        var elements = new List<Element> { view, outline };
        if (hostCategory is { } host) elements.Add(new() { Id = 450, CategoryId = (int)host });
        if (covered) elements.Add(blocker);
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = elements,
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
            {
                [51] = ((int)category, -1, 1, 1, 0x0000ff, -1),
            },
            PenWidthTable = (new Dictionary<int, double[]> { [100] = [1d / 864] }, []),
        });
        var page = new PdfDocument().AddPage(new PdfPageSize(200, 200));

        var frame = ShadedViewport.Render(page, document, view, 100, 100, 100)!.Value;
        var image = Assert.IsType<PdfRasterImage>(Assert.Single(page.Images));
        bool red = Enumerable.Range(0, image.Width * image.Height)
            .Any(i => image.Rgb[3 * i] == 255 && image.Rgb[3 * i + 1] == 0 && image.Rgb[3 * i + 2] == 0);

        Assert.Equal(expectedInk, red);
        if (!covered)
            Assert.Equal(FeetToMillimetres * (4 / 100d + (expectedInk ? 1d / 864 : 0)), frame.Width, 8);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ShadedViewport_StrokesOnlyVisibleEntourageMeshEdges(bool showEdges)
    {
        var view = View(300, "Solar Analysis", 0);
        view.ViewCrop = new(0, 0, 10, [1, 0, 0], [0, 1, 0], [0, 0, -1], -100, -100, 100, 100, false);
        view.OrthographicModelBounds = new([0, 0, 0], [[1, 0, 0], [0, 1, 0], [0, 0, 1]],
            [2, -2, 2, -2, 5, 0], [true, true, true, true, true, true]);
        view.SolarStudy = new([-2, -2, 0, 2, 2, 3], 150, 0, 0, 0, 0, 0, 0, ShowEdges: showEdges);
        var car = new Element
        {
            Id = 400,
            CategoryId = (int)BuiltInCategory.OST_Entourage,
            Geometry = new()
            {
                Faces =
                [
                    new GeoFace { Normal = [0, 0, 1], PolygonMesh = true, OuterVertices = [[-2, -2, 1], [2, -2, 1], [2, 2, 1]] },
                    new GeoFace { Normal = [0, 0, 1], PolygonMesh = true, OuterVertices = [[-2, -2, 1], [2, 2, 1], [-2, 2, 1]] },
                ],
            },
        };
        var red = new Element { Id = 502 };
        Add(red, BuiltInParameter.MATERIAL_PARAM_COLOR, StorageType.Integer, 0x0000ff);
        var cover = new Element
        {
            Id = 401,
            CategoryId = (int)BuiltInCategory.OST_Walls,
            Geometry = new()
            {
                Faces = [new GeoFace
                {
                    Normal = [0, 0, 1], RenderStyleId = red.Id,
                    OuterVertices = [[-0.5, -0.5, 2], [0.5, -0.5, 2], [0.5, 0.5, 2], [-0.5, 0.5, 2]],
                }],
            },
        };
        var page = new PdfDocument().AddPage(new PdfPageSize(200, 200));
        Assert.NotNull(ShadedViewport.Render(page, Document(view, car, cover, red), view, 100, 100, 100));
        var image = Assert.IsType<PdfRasterImage>(Assert.Single(page.Images));

        byte Red(int x, int y) => image.Rgb[3 * (y * image.Width + x)];
        int quarter = image.Width / 4;
        Assert.Equal(showEdges, Red(quarter, image.Height - 1 - quarter) < 192);
        Assert.Equal((byte)255, Red(image.Width / 2, image.Height / 2));
        Assert.Equal((byte)192, Red(quarter, quarter));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void ShadedViewport_PrintsVisibleSavedTerrainContoursInSolarStudies(bool showEdges, bool hideSecondary)
    {
        var view = View(300, "Solar Analysis", 0);
        view.ViewCrop = new(0, 0, 10, [1, 0, 0], [0, 1, 0], [0, 0, -1], -100, -100, 100, 100, false);
        view.OrthographicModelBounds = new([0, 0, 0], [[1, 0, 0], [0, 1, 0], [0, 0, 1]],
            [5, -5, 2, -2, 6, -1], [true, true, true, true, true, true]);
        view.SolarStudy = new([-4, -4, 0, 4, 4, 5], 150, 0, 0, 0, 0, 0, 0, ShowEdges: showEdges);
        double[][] corners = [[-4, -4, 0], [4, -4, 4], [4, 4, 4], [-4, 4, 0]];
        double[] normal = [-1 / Math.Sqrt(5), 0, 2 / Math.Sqrt(5)];
        var terrain = new Element
        {
            Id = 400, CategoryId = (int)BuiltInCategory.OST_Topography, Geometry = new()
            {
                Faces = [new() { Normal = normal, OuterVertices = [corners[0], corners[1], corners[2]] },
                    new() { Normal = normal, OuterVertices = [corners[0], corners[2], corners[3]] }],
            },
        };
        var cover = new Element
        {
            Id = 401, CategoryId = (int)BuiltInCategory.OST_Roofs, Geometry = new()
            {
                Faces = [new() { Normal = [0, 0, 1], OuterVertices =
                    [[-2.5, -0.5, 5], [-1.5, -0.5, 5], [-1.5, 0.5, 5], [-2.5, 0.5, 5]] }],
            },
        };
        var info = new RevitFileInfo
        {
            Elements = [view, terrain, cover],
            SiteContours = new Dictionary<int, List<TfBlockDeserializer.SiteContour>>
            {
                [terrain.Id] = [new(1, true, [[(-2, -4), (-2, 4)], [(0, -4), (0, 4)]]),
                    new(3, false, [[(2, -4), (2, 4)]])],
            },
        };
        if (hideSecondary)
            info.ViewHiddenCategories = new Dictionary<int, HashSet<int>>
                { [view.Id] = [(int)BuiltInCategory.OST_SecondaryTopographyContours] };
        var page = new PdfDocument().AddPage(new PdfPageSize(200, 200));
        var frame = ShadedViewport.Render(page, RvtDocument.FromInfo(info), view, 100, 100, 100)!.Value;
        var image = Assert.IsType<PdfRasterImage>(Assert.Single(page.Images));
        byte InkAt(double x, double y)
        {
            int col = (int)((100 + x * 3.048 - frame.X) / frame.Width * image.Width);
            int row = (int)((frame.Y + frame.Height - 100 - y * 3.048) / frame.Height * image.Height);
            return Enumerable.Range(col - 1, 3).Min(column => image.Rgb[3 * (row * image.Width + column)]);
        }

        Assert.Equal(showEdges, InkAt(-2, -1.5) < 180);
        Assert.Equal(showEdges, InkAt(-2, 1.5) < 180);
        Assert.Equal(showEdges && !hideSecondary, InkAt(2, 1.5) < 180);
        Assert.Equal((byte)192, InkAt(-2, 0));
        Assert.Equal((byte)192, InkAt(0, 1.5));
    }

    [Theory]
    [InlineData(50, 0.04, false, 4.19921875, false, true)]
    [InlineData(75, 0.145, false, 6.298828125, false, true)]
    [InlineData(125, 0.04, false, 10, false, true)]
    [InlineData(50, 0.04, true, 2, false, true)]
    [InlineData(50, 0.04, true, 4.19921875, true, true)]
    // The fixed margin does not read the end segment length of the type, whatever the file stores in it.
    [InlineData(50, 1000, true, 4.19921875, true, true)]
    [InlineData(50, 1000, false, 4.19921875, false, true)]
    [InlineData(75, 0.145, true, 6.298828125, true, true)]
    [InlineData(50, 0.04, false, 10, true, false)]
    [InlineData(50, 100, false, 10, false, false)]
    public void PlanGridEndsRespectTheModelCropAndScale(int scale, double endSegmentFeet,
        bool annotationCrop, double addedFeet, bool emptyPlanMap, bool modelCrop)
    {
        var view = View(300, "Plan", 0);
        view.ViewAnnotationCropActive = annotationCrop;
        var crop = new ViewCropFrame(0, 0, 0, [1, 0, 0], [0, 1, 0], [0, 0, -1], -5, -5, 5, 5, modelCrop);
        var grid = new Element
        {
            Id = 400, CategoryId = (int)BuiltInCategory.OST_Grids, TypeId = 401,
            Location = new LocationCurve { CurveType = "Line", StartPoint = [0, -15, 0], EndPoint = [0, 15, 0] },
        };
        var symbol = new Element
        {
            Id = 402, FamilyName = "M_Grid Head - Circle", BoundingBox = [-0.02, -0.02, 0, 0.02, 0.02, 0],
        };
        var info = new RevitFileInfo
        {
            Elements = [view, grid, symbol],
            DatumExtents = new Dictionary<int, TfBlockDeserializer.ViewDatumExtents>
            {
                [view.Id] = new(view.Id, [0, 0, -1], new(), EmptyPlanMap: emptyPlanMap),
            },
            DatumHeads = new Dictionary<int, TfBlockDeserializer.DatumHead>
            {
                [grid.TypeId] = new(symbol.Id, 2, endSegmentFeet, false, true),
            },
        };

        var result = Assert.Single(PlanPrinter.CollectPlanGrids(RvtDocument.FromInfo(info), view, crop, scale)!);

        Assert.Equal(-(5 + addedFeet) * FeetToMillimetres, result.Start.Y, 8);
        Assert.Equal((5 + addedFeet) * FeetToMillimetres, result.End.Y, 8);
        Assert.True(result.StartBubble);
        Assert.False(result.EndBubble);
    }

    // A margin that the end segment length of the type sets must be a plausible length on paper; any other value
    // leaves the grids to the fallback drawing.
    [Theory]
    [InlineData(1000)]
    [InlineData(0)]
    [InlineData(1)]
    public void PlanGridsLeaveAnImplausibleEndSegmentMarginToTheFallbackDrawing(double endSegmentFeet)
    {
        var view = View(300, "Plan", 0);
        view.ViewAnnotationCropActive = true;
        var crop = new ViewCropFrame(0, 0, 0, [1, 0, 0], [0, 1, 0], [0, 0, -1], -5, -5, 5, 5, true);
        var grid = new Element
        {
            Id = 400, CategoryId = (int)BuiltInCategory.OST_Grids, TypeId = 401,
            Location = new LocationCurve { CurveType = "Line", StartPoint = [0, -15, 0], EndPoint = [0, 15, 0] },
        };
        var symbol = new Element
        {
            Id = 402, FamilyName = "M_Grid Head - Circle", BoundingBox = [-0.02, -0.02, 0, 0.02, 0.02, 0],
        };
        var info = new RevitFileInfo
        {
            Elements = [view, grid, symbol],
            DatumExtents = new Dictionary<int, TfBlockDeserializer.ViewDatumExtents>
            {
                [view.Id] = new(view.Id, [0, 0, -1], new(), EmptyPlanMap: false),
            },
            DatumHeads = new Dictionary<int, TfBlockDeserializer.DatumHead>
            {
                [grid.TypeId] = new(symbol.Id, 2, endSegmentFeet, false, true),
            },
        };

        Assert.Null(PlanPrinter.CollectPlanGrids(RvtDocument.FromInfo(info), view, crop, 50));
    }

    // A grid type without a center segment (style 1) prints only its end segments. The view keeps their lengths in
    // model feet, the end one first, and -1 for the type's own length on paper (0.04 ft at 1:50 is 2 ft). The grid
    // runs from -12 ft to 12 ft. Any other style, a length that is missing or zero, end segments that meet, and a
    // crop that trims the grid leave it as one line.
    [Theory]
    [InlineData(1, 0.04, 3, 5, false, 50, -7d, 9d)]
    [InlineData(1, 0.04, -1, -1, false, 50, -10d, 10d)]
    [InlineData(1, 0.04, -1, 5, false, 50, -7d, 10d)]
    [InlineData(1, null, 3, 5, false, 50, -7d, 9d)]
    [InlineData(1, 0.04, -1, -1, true, 125, -7d, 7d)]
    [InlineData(1, null, -1, -1, false, 50, null, null)]
    [InlineData(1, 0d, -1, -1, false, 50, null, null)]
    [InlineData(1, 0.04, 0, 0, false, 50, null, null)]
    [InlineData(1, 0.04, 13, 12, false, 50, null, null)]
    [InlineData(1, 0.04, -1, -1, true, 50, null, null)]
    [InlineData(0, 0.04, 3, 5, false, 50, null, null)]
    [InlineData(2, 0.04, 3, 5, false, 50, null, null)]
    [InlineData(null, 0.04, 3, 5, false, 50, null, null)]
    public void PlanGridsWithoutACenterSegmentPrintTheirEndSegments(int? centerStyle, double? typeFeet,
        double endFeet, double startFeet, bool modelCrop, int scale, double? startPieceEndFeet, double? endPieceStartFeet)
    {
        var view = View(300, "Plan", 0);
        view.ViewAnnotationCropActive = false;
        var crop = new ViewCropFrame(0, 0, 0, [1, 0, 0], [0, 1, 0], [0, 0, -1], -5, -5, 5, 5, modelCrop);
        var grid = new Element
        {
            Id = 400, CategoryId = (int)BuiltInCategory.OST_Grids, TypeId = 401,
            Location = new LocationCurve { CurveType = "Line", StartPoint = [0, -12, 0], EndPoint = [0, 12, 0] },
        };
        var symbol = new Element
        {
            Id = 402, FamilyName = "M_Grid Head - Circle", BoundingBox = [-0.02, -0.02, 0, 0.02, 0.02, 0],
        };
        var info = new RevitFileInfo
        {
            Elements = [view, grid, symbol],
            DatumExtents = new Dictionary<int, TfBlockDeserializer.ViewDatumExtents>
            {
                [view.Id] = new(view.Id, [0, 0, -1],
                    new() { [grid.Id] = new(0, 0, 0, null, EndSegmentLengths: (endFeet, startFeet)) }),
            },
            DatumHeads = new Dictionary<int, TfBlockDeserializer.DatumHead>
            {
                [grid.TypeId] = new(symbol.Id, 2, typeFeet, false, true, 0, centerStyle),
            },
        };

        var result = Assert.Single(PlanPrinter.CollectPlanGrids(RvtDocument.FromInfo(info), view, crop, scale)!);

        if (startPieceEndFeet is null || endPieceStartFeet is null)
        {
            Assert.Null(result.Gap);
            return;
        }
        Assert.NotNull(result.Gap);
        Assert.Equal(0, result.Gap.StartPieceEnd.X, 8);
        Assert.Equal(startPieceEndFeet.Value * FeetToMillimetres, result.Gap.StartPieceEnd.Y, 8);
        Assert.Equal(0, result.Gap.EndPieceStart.X, 8);
        Assert.Equal(endPieceStartFeet.Value * FeetToMillimetres, result.Gap.EndPieceStart.Y, 8);
    }

    [Theory]
    [InlineData(true, 64, 128, 128)]
    [InlineData(false, 192, 192, 192)]
    public void ShadedViewport_UsesSolidProjectionFillForTheSavedCategory(bool solid, byte red, byte green, byte blue)
    {
        int category = (int)BuiltInCategory.OST_MechanicalEquipment;
        var view = View(300, "Mechanical Detail", 0);
        view.ViewCrop = new(0, 0, 10, [1, 0, 0], [0, 1, 0], [0, 0, -1], -100, -100, 100, 100, false);
        view.OrthographicModelBounds = new([0, 0, 0], [[1, 0, 0], [0, 1, 0], [0, 0, 1]],
            [2, -2, 2, -2, 5, 0], [true, true, true, true, true, true]);
        view.HasSavedOrthographicProjection = true;
        view.OrthographicDisplay = new(4, false, true, 0)
        {
            CategoryProjectionFills = new Dictionary<int, (int, int)> { [category] = (501, 0x00808040) },
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [view, new Element
            {
                Id = 400, CategoryId = category,
                Geometry = new()
                {
                    Faces = [new() { Normal = [0, 0, 1], OuterVertices = [[-1, -1, 1], [1, -1, 1], [0, 1, 1]] }],
                },
            }],
            FillPatterns = new Dictionary<int, (string Name, IReadOnlyList<TfBlockDeserializer.PatternGrid> Grids)>
            {
                [501] = ("Pattern", solid ? [] : [new(0, 0, 0, 0, 1, [], 1, 0)]),
            },
        });
        var page = new PdfDocument().AddPage(new PdfPageSize(200, 200));
        ShadedViewport.Render(page, document, view, 100, 100, 100);
        var image = Assert.IsType<PdfRasterImage>(Assert.Single(page.Images));
        int pixel = 3 * ((image.Height / 2) * image.Width + image.Width / 2);
        Assert.Equal((red, green, blue), (image.Rgb[pixel], image.Rgb[pixel + 1], image.Rgb[pixel + 2]));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void ShadedViewport_RespectsSavedCategoryVisibility(bool hidden, bool savedModel)
    {
        var view = View(300, "Solar Analysis", 0);
        view.ViewCrop = new(0, 0, 10, [1, 0, 0], [0, 1, 0], [0, 0, -1], -100, -100, 100, 100, false);
        view.OrthographicModelBounds = new([0, 0, 0], [[1, 0, 0], [0, 1, 0], [0, 0, 1]],
            [2, -2, 2, -2, 5, 0], [true, true, true, true, true, true]);
        int category = (int)BuiltInCategory.OST_Lights;
        if (savedModel)
        {
            view.HasSavedOrthographicProjection = true;
            view.OrthographicDisplay = new(4, true, false, 0) { HiddenCategories = hidden ? [category] : [] };
            Assert.True(ShadedViewport.SupportsSavedModelView(view));
        }
        var model = new Element
        {
            Id = 400, CategoryId = category,
            Geometry = new()
            {
                Faces = [new() { Normal = [0, 0, 1], OuterVertices = [[-1, -1, 1], [1, -1, 1], [0, 1, 1]] }],
            },
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo { Elements = [view, model] });
        if (hidden && !savedModel)
            document.RawData.ViewHiddenCategories = new Dictionary<int, HashSet<int>> { [view.Id] = [category] };
        var page = new PdfDocument().AddPage(new PdfPageSize(200, 200));

        Assert.Equal(!hidden, ShadedViewport.Render(page, document, view, 100, 100, 100).HasValue);
        Assert.Equal(hidden ? 0 : 1, page.Images.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ShadedViewport_RespectsTheSavedVisibilityOfAMeshSubcategory(bool hidden)
    {
        var view = View(300, "Solar Analysis", 0);
        view.ViewCrop = new(0, 0, 10, [1, 0, 0], [0, 1, 0], [0, 0, -1], -100, -100, 100, 100, false);
        view.OrthographicModelBounds = new([0, 0, 0], [[1, 0, 0], [0, 1, 0], [0, 0, 1]],
            [2, -2, 2, -2, 5, 0], [true, true, true, true, true, true]);
        const int style = 700, lightSource = (int)BuiltInCategory.OST_LightingFixtureSource;
        var lamp = new Element
        {
            Id = 400, CategoryId = (int)BuiltInCategory.OST_LightingFixtures,
            Geometry = new()
            {
                Faces =
                [
                    new()
                    {
                        Normal = [0, 0, 1], OuterVertices = [[-1, -1, 1], [1, -1, 1], [0, 1, 1]],
                        PolygonMesh = true, PolyMeshStyle = style,
                    },
                ],
            },
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo { Elements = [view, lamp] });
        document.RawData.GraphicsStyles = new Dictionary<int, (int Material, int Category)> { [style] = (-1, lightSource) };
        if (hidden) document.RawData.ViewHiddenCategories = new Dictionary<int, HashSet<int>> { [view.Id] = [lightSource] };
        var page = new PdfDocument().AddPage(new PdfPageSize(200, 200));

        Assert.Equal(!hidden, ShadedViewport.Render(page, document, view, 100, 100, 100).HasValue);
        Assert.Equal(hidden ? 0 : 1, page.Images.Count);
    }

    [Theory]
    [InlineData(1, true, true, true, false, true)]
    [InlineData(2, true, true, true, false, false)]
    [InlineData(2, true, true, true, true, true)]
    [InlineData(2, true, true, false, false, true)]
    [InlineData(2, false, true, true, false, true)]
    [InlineData(2, true, false, true, false, true)]
    public void ShadedViewport_UsesTheSavedRpcOutlineAgainstActiveBoxPlanes(
        int upperOutline, bool rpc, bool headerOutline, bool upperPlaneActive, bool alignsWithBox, bool visible)
    {
        var view = View(300, "Solar Analysis", 0);
        view.ViewCrop = new(0, 0, 10, [1, 0, 0], [0, 1, 0], [0, 0, -1], -100, -100, 100, 100, false);
        double diagonal = Math.Sqrt(0.5);
        view.OrthographicModelBounds = new([0, 0, 0], [[diagonal, diagonal, 0], [-diagonal, diagonal, 0], [0, 0, 1]],
            [2, -2, 4, -4, 5, 0], [upperPlaneActive, true, true, true, true, true]);
        var type = new Element
        {
            Id = 401, BoundingBox = [-1, -1, 0, upperOutline, upperOutline, 2], BoundingBoxIsHeaderOutline = true,
        };
        if (rpc) Add(type, BuiltInParameter.RENDER_RPC_FILENAME, StorageType.String, "rpc");
        var model = new Element
        {
            Id = 400, TypeId = type.Id, CategoryId = (int)BuiltInCategory.OST_Planting,
            BoundingBox = alignsWithBox
                ? [-diagonal * (1 + upperOutline), -2 * diagonal, 0,
                    diagonal * (1 + upperOutline), 2 * diagonal * upperOutline, 2]
                : type.BoundingBox!.ToArray(),
            BoundingBoxIsHeaderOutline = headerOutline,
            Transform = new()
            {
                SymbolId = type.Id,
                BasisX = alignsWithBox ? [diagonal, diagonal, 0] : [1, 0, 0],
                BasisY = alignsWithBox ? [-diagonal, diagonal, 0] : [0, 1, 0],
                BasisZ = [0, 0, 1],
            },
            Geometry = new()
            {
                Faces = [new() { Normal = [0, 0, 1], OuterVertices = [[-1, -1, 1], [1, -1, 1], [0, 1, 1]] }],
            },
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo { Elements = [view, model, type] });
        var page = new PdfDocument().AddPage(new PdfPageSize(200, 200));

        Assert.Equal(visible, ShadedViewport.Render(page, document, view, 100, 100, 100).HasValue);
        Assert.Equal(visible ? 1 : 0, page.Images.Count);
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public void ShadedViewport_DrawsTheBackOfRpcPolygonMeshes(bool rpc, bool polygonMesh, bool visible)
    {
        var view = View(300, "Solar Analysis", 0);
        view.ViewCrop = new(0, 0, 10, [1, 0, 0], [0, 1, 0], [0, 0, -1], -100, -100, 100, 100, false);
        view.OrthographicModelBounds = new([0, 0, 0], [[1, 0, 0], [0, 1, 0], [0, 0, 1]],
            [2, -2, 2, -2, 5, 0], [true, true, true, true, true, true]);
        var type = new Element { Id = 401 };
        if (rpc) Add(type, BuiltInParameter.RENDER_RPC_FILENAME, StorageType.String, "rpc");
        var face = new GeoFace
        {
            Normal = [0, 0, -1], PolygonMesh = polygonMesh,
            OuterVertices = [[-1, -1, 1], [0, 1, 1], [1, -1, 1]],
        };
        var model = new Element
        {
            Id = 400, TypeId = type.Id, CategoryId = (int)BuiltInCategory.OST_Planting,
            Geometry = new() { Faces = [face] },
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo { Elements = [view, model, type] });
        var page = new PdfDocument().AddPage(new PdfPageSize(200, 200));

        Assert.Equal(visible, ShadedViewport.Render(page, document, view, 100, 100, 100).HasValue);
        Assert.Equal(new double[] { 0, 0, -1 }, face.Normal);
    }

    [Theory]
    [InlineData(null, 0, 7, 0x243858)]
    [InlineData(20, 0, 7, 0x0d1521)]
    [InlineData(20, 50, 7, 0x0d1521)]
    [InlineData(100, 50, 12, 0x34517f)]
    public void ShadedViewport_UsesTheModelBoxBottomAndSavedLightForTerrainCuts(
        int? sunlightIntensity, int shadowIntensity, int month, int expectedColor)
    {
        var view = View(300, "Solar Analysis", 0);
        view.ViewCrop = new(0, 0, 10, [1, 0, 0], [0, 0.6, 0.8], [0, 0.8, -0.6], -100, -100, 100, 100, false);
        view.OrthographicModelBounds = new([0, 1, 0], [[1, 0, 0], [0, 1, 0], [0, 0, 1]],
            [4, 0, 3, 0, 4, 0], [true, true, true, true, true, true]);
        var terrain = new Element
        {
            Id = 400,
            CategoryId = (int)BuiltInCategory.OST_Topography,
            Geometry = new()
            {
                Faces = [new() { Normal = [0, 0, 1], OuterVertices = [[0, 0, 2], [4, 0, 2], [4, 4, 2], [0, 4, 2]] }],
            },
        };
        var soil = new Element { Id = 501 };
        Add(soil, BuiltInParameter.MATERIAL_PARAM_COLOR, StorageType.Integer, 0x243858);
        var level = new Element { Id = 502 };
        Add(level, BuiltInParameter.LEVEL_ELEV, StorageType.Double, 4d);
        if (sunlightIntensity.HasValue)
        {
            uint packedMonth = (2024u << 20) | ((uint)month << 16);
            uint firstNoon = packedMonth | (14u << 11) | (12u << 6);
            uint lastAfternoon = packedMonth | (21u << 11) | (14u << 6);
            view.SolarStudy = new([0, 0, 0, 4, 4, 4], 100, level.Id, 0, firstNoon, lastAfternoon,
                3, 1, shadowIntensity, SunlightIntensity: sunlightIntensity);
        }
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [view, terrain, soil, level],
            SiteCutGraphics = (-10, 501),
            SharedTransformIsActiveLocation = true,
            SharedTransform = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0],
            SiteLatitudeRadians = 0,
            SiteLongitudeRadians = 0,
            SiteTimeZoneHours = 0,
        });
        var page = new PdfDocument().AddPage(new PdfPageSize(200, 200));

        var frame = ShadedViewport.Render(page, document, view, 50, 60, 100);

        var bounds = Assert.IsType<(double X, double Y, double Width, double Height)>(frame);
        Assert.Equal(60 + 0.6 * 3.048 - 8 * 3.048, bounds.Y, 8);
        var image = Assert.IsType<PdfRasterImage>(Assert.Single(page.Images));
        Assert.Equal(new byte[] { (byte)expectedColor, (byte)(expectedColor >> 8), (byte)(expectedColor >> 16) }, image.Rgb[^3..]);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void ShadedViewport_ProjectsGroundShadowsBeyondTheSectionBox(bool cropShadow, bool includeFamilyDefinition)
    {
        const int scale = 100;
        const double anchor = 100;
        const double factor = 304.8 / scale;
        const double casterHeight = 4;
        var view = View(300, "Solar Analysis", 0);
        var camera = new ViewCropFrame(0, 0, 10, [1, 0, 0], [0, 1, 0], [0, 0, -1],
            -10, -10, cropShadow ? 1 : 10, 10, cropShadow);
        view.ViewCrop = camera;
        view.OrthographicModelBounds = new([0, 0, 0], [[1, 0, 0], [0, 1, 0], [0, 0, 1]],
            [1, -2, 2, -2, 6, -1], [true, true, true, true, true, true]);
        var floor = new Element
        {
            Id = 400,
            CategoryId = (int)BuiltInCategory.OST_Floors,
            Geometry = new()
            {
                Faces = [new() { Normal = [0, 0, 1], OuterVertices = [
                    [-1, -1, casterHeight], [3, -1, casterHeight], [3, 1, casterHeight], [-1, 1, casterHeight]] }],
            },
        };
        var level = new Element { Id = 501 };
        Add(level, BuiltInParameter.LEVEL_ELEV, StorageType.Double, 0d);
        List<Element> elements = [view, floor, level];
        if (includeFamilyDefinition)
        {
            var family = new Element { Id = 502, NativeRootClassName = "Family", NativeRootClassChain = ["Family"] };
            var definitionMember = new Element
            {
                Id = 503, SerializedOwningElementId = family.Id, CategoryId = (int)BuiltInCategory.OST_Floors,
                Geometry = new()
                {
                    Faces = [new() { Normal = [0, 0, 1], OuterVertices =
                        [[-1, -1, 5], [3, -1, 5], [3, 1, 5], [-1, 1, 5]] }],
                },
            };
            elements.AddRange([family, definitionMember]);
        }
        const uint first = (2024u << 20) | (3u << 16) | (20u << 11) | (14u << 6);
        const uint last = (2024u << 20) | (3u << 16) | (22u << 11) | (16u << 6);
        view.SolarStudy = new([-2, -2, 0, 4, 4, 6], 100, level.Id, 0, first, last, 3, 1, ShadowIntensity: 50);
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = elements,
            SharedTransformIsActiveLocation = true,
            SharedTransform = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0],
            SiteLatitudeRadians = 0,
            SiteLongitudeRadians = 0,
            SiteTimeZoneHours = 0,
        });
        var solar = SolarStudyOverlay.Create(document, view, camera, factor, _ => (0, 0, 0));
        var sun = Assert.IsType<System.Numerics.Vector3>(solar?.ModelSunDirection);
        double shiftX = -casterHeight * sun.X / sun.Z;
        double shiftY = -casterHeight * sun.Y / sun.Z;
        Assert.True(shiftX > 1);
        var page = new PdfDocument().AddPage(new PdfPageSize(200, 200));

        var frame = Assert.IsType<(double X, double Y, double Width, double Height)>(
            ShadedViewport.Render(page, document, view, anchor, anchor, scale));

        double expectedRight = anchor + factor * (cropShadow ? 1 : 1 + shiftX);
        Assert.Equal(expectedRight, frame.X + frame.Width, 5);
        if (cropShadow) return;
        var image = Assert.IsType<PdfRasterImage>(Assert.Single(page.Images));
        int column = (int)((anchor + factor * shiftX - frame.X) * image.Width / frame.Width);
        int row = (int)((frame.Y + frame.Height - anchor - factor * shiftY) * image.Height / frame.Height);
        int pixel = 3 * (row * image.Width + column);
        Assert.Equal(new byte[] { 128, 128, 128 }, image.Rgb[pixel..(pixel + 3)]);
    }

    [Theory]
    [InlineData(null, 0, 64)]
    [InlineData(0, 0, 77)]
    [InlineData(0, 50, 109)]
    [InlineData(0, 100, 141)]
    [InlineData(0, 50, 182, true)]
    public void ShadedViewport_UsesSavedSmoothnessForSolarFaces(
        int? sunlightIntensity, int smoothness, byte expected, bool transparent = false)
    {
        var view = View(300, "Solar Analysis", 0);
        view.ViewCrop = new(0, 0, 10, [1, 0, 0], [0, 1, 0], [0, 0, -1], -100, -100, 100, 100, false);
        view.OrthographicModelBounds = new([0, 0, 0], [[1, 0, 0], [0, 1, 0], [0, 0, 1]],
            [5, -5, 5, -5, 5, -5], [true, true, true, true, true, true]);
        var material = new Element { Id = 501, SerializedMaterialTransparency = transparent ? 0.5 : 0 };
        Add(material, BuiltInParameter.MATERIAL_PARAM_COLOR, StorageType.Integer, 0x404040);
        Add(material, BuiltInParameter.MATERIAL_PARAM_SHININESS, StorageType.Integer, 0);
        Add(material, BuiltInParameter.MATERIAL_PARAM_SMOOTHNESS, StorageType.Integer, smoothness);
        var level = new Element { Id = 502 };
        Add(level, BuiltInParameter.LEVEL_ELEV, StorageType.Double, 0d);
        var floor = new Element
        {
            Id = 400,
            CategoryId = (int)BuiltInCategory.OST_Floors,
            Geometry = new()
            {
                Faces = [new() { Normal = [0, 0, 1], RenderStyleId = material.Id,
                    OuterVertices = [[-2, -2, 2], [2, -2, 2], [2, 2, 2], [-2, 2, 2]] }],
            },
        };
        const uint firstNoon = (2024u << 20) | (3u << 16) | (20u << 11) | (12u << 6);
        const uint lastAfternoon = (2024u << 20) | (3u << 16) | (22u << 11) | (14u << 6);
        view.SolarStudy = new([-2, -2, 0, 2, 2, 2], 100, level.Id, 0, firstNoon, lastAfternoon,
            3, 1, SunlightIntensity: sunlightIntensity);
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [view, floor, material, level],
            SharedTransformIsActiveLocation = true,
            SharedTransform = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0],
            SiteLatitudeRadians = 0,
            SiteLongitudeRadians = 0,
            SiteTimeZoneHours = 0,
        });
        var page = new PdfDocument().AddPage(new PdfPageSize(200, 200));

        Assert.NotNull(ShadedViewport.Render(page, document, view, 100, 100, 100));

        var image = Assert.IsType<PdfRasterImage>(Assert.Single(page.Images));
        int center = 3 * (image.Width * (image.Height / 2) + image.Width / 2);
        Assert.Equal(new byte[] { expected, expected, expected }, image.Rgb[center..(center + 3)]);
    }

    // A face of the Shaded 3D view below, looking from +Z and -Y: its right axis is X, its up axis tilts 37° off Z.
    private static (double[] Normal, double[][] Vertices) SavedViewFace(string name) => name switch
    {
        "top" => ([0, 0, 1], [[-1, -1, 1], [1, -1, 1], [1, 1, 1], [-1, 1, 1]]),
        "front" => ([0, -1, 0], [[-1, -1, 0], [1, -1, 0], [1, -1, 2], [-1, -1, 2]]),
        "roof" => ([Math.Sqrt(0.5), 0, Math.Sqrt(0.5)], [[0, -1, 1], [1, -1, 0], [1, 1, 0], [0, 1, 1]]),
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    private static ViewLighting SavedViewLighting(double azimuthDegrees, double altitudeDegrees, long sunlight = 100,
        int shadowIntensity = 0, bool castShadows = false, long ambient = 0, long scheme = 1, bool followsCamera = true) =>
        new(scheme, ambient, sunlight, shadowIntensity, 700, castShadows ? 1 : 0, 0)
        {
            ViewRelativeSun = followsCamera ? (azimuthDegrees * Math.PI / 180, altitudeDegrees * Math.PI / 180) : null,
        };

    private static (byte Red, byte Green, byte Blue) RenderSavedView(ViewLighting? lighting, string face,
        (int Pattern, int Color)? projectionFill = null, int surfaces = 4, (int Shading, int? Asset)? material = null)
    {
        int category = (int)BuiltInCategory.OST_MechanicalEquipment;
        var (normal, vertices) = SavedViewFace(face);
        var view = View(300, "Shaded 3D", 0);
        view.ViewCrop = new(0, 0, 10, [1, 0, 0], [0, 0.6, 0.8], [0, 0.8, -0.6], -100, -100, 100, 100, false);
        view.OrthographicModelBounds = new([0, 0, 0], [[1, 0, 0], [0, 1, 0], [0, 0, 1]],
            [5, -5, 5, -5, 5, -5], [true, true, true, true, true, true]);
        view.HasSavedOrthographicProjection = true;
        view.OrthographicDisplay = new(surfaces, false, projectionFill.HasValue, 0)
        {
            Lighting = lighting,
            CategoryProjectionFills = projectionFill is { } fill
                ? new Dictionary<int, (int, int)> { [category] = fill } : null,
        };
        var surfaceMaterial = new Element { Id = 501, SerializedMaterialAssetColor = material?.Asset };
        if (material is { } stored) Add(surfaceMaterial, BuiltInParameter.MATERIAL_PARAM_COLOR, StorageType.Integer, stored.Shading);
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [view, new Element
            {
                Id = 400, CategoryId = category,
                Geometry = new() { Faces = [new()
                {
                    Normal = normal, OuterVertices = [.. vertices], RenderStyleId = material.HasValue ? surfaceMaterial.Id : null,
                }] },
            }, .. material.HasValue ? new[] { surfaceMaterial } : Array.Empty<Element>()],
            FillPatterns = new Dictionary<int, (string Name, IReadOnlyList<TfBlockDeserializer.PatternGrid> Grids)>
            {
                [501] = ("Pattern", []),
            },
        });
        var page = new PdfDocument().AddPage(new PdfPageSize(200, 200));
        Assert.NotNull(ShadedViewport.Render(page, document, view, 100, 100, 100));
        var image = Assert.IsType<PdfRasterImage>(Assert.Single(page.Images));
        int pixel = 3 * ((image.Height / 2) * image.Width + image.Width / 2);
        return (image.Rgb[pixel], image.Rgb[pixel + 1], image.Rgb[pixel + 2]);
    }

    [Theory]
    // The sun is saved in the camera's frame: azimuth from the viewing direction towards the right, altitude towards the
    // view's up axis. Each tone is 128 (the grey of a face without a material) times the saved light floor plus
    // the face's cosine to the sun, worked out by hand for the view above.
    [InlineData("top", 0, 100, 96)]
    [InlineData("top", 0, 50, 86)]
    [InlineData("front", 0, 100, 45)]
    [InlineData("roof", 0, 100, 81)]
    [InlineData("roof", 45, 100, 131)]
    [InlineData("roof", -45, 100, 67)]
    public void ShadedViewport_LightsASavedShadedViewFromTheSunThatFollowsTheCamera(
        string face, double azimuth, long sunlight, byte expected)
    {
        var (red, green, blue) = RenderSavedView(SavedViewLighting(azimuth, 60, sunlight), face);

        Assert.Equal((expected, expected, expected), (red, green, blue));
    }

    [Theory]
    [InlineData(1, 20, 60, true)]
    [InlineData(0, 0, 60, true)]
    [InlineData(1, 0, 0, true)]
    [InlineData(1, 0, 60, false)]
    public void ShadedViewport_KeepsTheUnlitToneWhenTheSavedLightIsNotTheCalibratedOne(
        long scheme, long ambient, double altitude, bool followsCamera)
    {
        var lighting = SavedViewLighting(0, altitude, ambient: ambient, scheme: scheme, followsCamera: followsCamera);

        Assert.Equal(((byte)192, (byte)192, (byte)192), RenderSavedView(lighting, "top"));
    }

    [Theory]
    [InlineData("front", true, 40, 27)]
    [InlineData("front", false, 40, 45)]
    [InlineData("front", true, 0, 45)]
    [InlineData("top", true, 40, 96)]
    public void ShadedViewport_DarkensTheFacesTurnedFromTheSavedSunByTheSavedShadowIntensity(
        string face, bool castShadows, int intensity, byte expected)
    {
        var lighting = SavedViewLighting(0, 60, shadowIntensity: intensity, castShadows: castShadows);

        Assert.Equal((expected, expected, expected), RenderSavedView(lighting, face));
    }

    [Theory]
    [InlineData(false, 58)]
    [InlineData(true, 96)]
    public void ShadedViewport_CastsTheShadowOfAnOpaquePlateButNotOfGlassInASavedShadedView(bool glass, byte expected)
    {
        var view = View(300, "Shaded 3D", 0);
        view.ViewCrop = new(0, 0, 0, [1, 0, 0], [0, 0.6, 0.8], [0, 0.8, -0.6], -100, -100, 100, 100, false);
        view.OrthographicModelBounds = new([0, 0, 0], [[1, 0, 0], [0, 1, 0], [0, 0, 1]],
            [5, -5, 5, -5, 5, -5], [true, true, true, true, true, true]);
        view.HasSavedOrthographicProjection = true;
        view.OrthographicDisplay = new(4, false, false, 0) { Lighting = SavedViewLighting(0, 60, shadowIntensity: 40, castShadows: true) };
        var pane = new Element { Id = 501, SerializedMaterialTransparency = glass ? 0.5 : 0 };
        Add(pane, BuiltInParameter.MATERIAL_PARAM_COLOR, StorageType.Integer, 0x808080);
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements =
            [
                view,
                new Element
                {
                    Id = 400, CategoryId = (int)BuiltInCategory.OST_Floors,
                    Geometry = new() { Faces = [new() { Normal = [0, 0, 1], OuterVertices =
                        [[-3, -5, 0], [3, -5, 0], [3, 3, 0], [-3, 3, 0]] }] },
                },
                new Element
                {
                    Id = 401, CategoryId = (int)BuiltInCategory.OST_Floors,
                    Geometry = new() { Faces = [new() { Normal = [0, 0, 1], RenderStyleId = pane.Id, OuterVertices =
                        [[-1, -1, 1], [1, -1, 1], [1, 1, 1], [-1, 1, 1]] }] },
                },
                pane,
            ],
        });
        var page = new PdfDocument().AddPage(new PdfPageSize(200, 200));
        var frame = Assert.IsType<(double X, double Y, double Width, double Height)>(
            ShadedViewport.Render(page, document, view, 100, 100, 100));
        var image = Assert.IsType<PdfRasterImage>(Assert.Single(page.Images));
        // The sun is (0, 0.92, 0.39) in the model: the plate, one foot up, shadows the floor 2.34 feet towards -Y.
        const double factor = 304.8 / 100, shadowY = -0.9196152422706633 / 0.3928203230275509;
        double screenX = 100, screenY = 100 + factor * 0.6 * shadowY;
        int column = (int)((screenX - frame.X) * image.Width / frame.Width);
        int row = (int)((frame.Y + frame.Height - screenY) * image.Height / frame.Height);
        int pixel = 3 * (row * image.Width + column);

        Assert.Equal(new byte[] { expected, expected, expected }, image.Rgb[pixel..(pixel + 3)]);
    }

    [Fact]
    public void ShadedViewport_LightsTheSolidProjectionFillOfASavedShadedView()
    {
        var (red, green, blue) = RenderSavedView(SavedViewLighting(0, 60), "top", (501, 0x00808040));

        Assert.Equal(((byte)48, (byte)96, (byte)96), (red, green, blue));
    }

    [Theory]
    // Realistic draws the colour of the appearance asset; Flat Colors, and a Realistic material without an asset colour, keep the
    // stored shading colour. The colours are Revit's 0x00BBGGRR: 0x00808040 is red 64, green 128, blue 128.
    [InlineData(8, 0x00808040, 0x00404080, 128, 64, 64)]
    [InlineData(7, 0x00808040, 0x00404080, 64, 128, 128)]
    [InlineData(8, 0x00808040, null, 64, 128, 128)]
    public void ShadedViewport_DrawsTheAppearanceAssetColourOfAMaterialInARealisticView(
        int surfaces, int shading, int? asset, byte red, byte green, byte blue)
    {
        Assert.Equal((red, green, blue),
            RenderSavedView(null, "top", surfaces: surfaces, material: (shading, asset)));
    }

    [Theory]
    // A Realistic face is the asset colour times a constant ambient 0.75 plus 0.7 of the diffuse sun, whatever the Sunlight slider
    // says: the samples' views at Sunlight 30 and 73 fit the same weights. The top face of the view below has a cosine of 0.3928
    // to the sun; the front face turns from it.
    [InlineData("top", 30, 66, 131, 131)]
    [InlineData("top", 73, 66, 131, 131)]
    [InlineData("front", 30, 48, 96, 96)]
    [InlineData("front", 73, 48, 96, 96)]
    public void ShadedViewport_LightsARealisticViewFromTheSunThatFollowsTheCamera(
        string face, long sunlight, byte red, byte green, byte blue)
    {
        Assert.Equal((red, green, blue), RenderSavedView(SavedViewLighting(0, 60, sunlight), face,
            surfaces: 8, material: (0x00ff00ff, 0x00808040)));
    }

    [Fact]
    public void ShadedViewport_StrokesTheTerrainBoxWithoutInkingCapSeams()
    {
        var view = View(300, "Solar Analysis", 0);
        view.ViewCrop = new(0, 0, 10, [1, 0, 0], [0, 0.6, 0.8], [0, 0.8, -0.6], -100, -100, 100, 100, false);
        view.OrthographicModelBounds = new([0, 1, 0], [[1, 0, 0], [0, 1, 0], [0, 0, 1]],
            [4, 0, 3, 0, 4, 0], [true, true, true, true, true, true]);
        var terrain = new Element
        {
            Id = 400, CategoryId = (int)BuiltInCategory.OST_Topography, Geometry = new()
            {
                Faces = [
                    new() { Normal = [0, 0, 1], OuterVertices = [[0, 0, 2], [2, 0, 2], [2, 4, 2], [0, 4, 2]] },
                    new() { Normal = [0, 0, 1], OuterVertices = [[2, 0, 2], [4, 0, 2], [4, 4, 2], [2, 4, 2]] },
                ],
            },
        };
        var soil = new Element { Id = 501 };
        Add(soil, BuiltInParameter.MATERIAL_PARAM_COLOR, StorageType.Integer, 0x808080);
        var document = RvtDocument.FromInfo(new RevitFileInfo { Elements = [view, terrain, soil], SiteCutGraphics = (-10, soil.Id) });
        var plain = Render(showEdges: false);
        var inked = Render(showEdges: true);
        Assert.Equal(plain.Width, inked.Width);
        Assert.Equal(plain.Height, inked.Height);
        int capHeight = (int)Math.Round(2 * 0.8 * 3.048 * 144 / 25.4);
        int topRow = plain.Height - capHeight;
        Assert.Contains(Enumerable.Range(topRow - 1, 3), row => Color(inked, row) < Color(plain, row));
        Assert.Contains(Enumerable.Range(plain.Height - 2, 2), row => Color(inked, row) < Color(plain, row));
        Assert.All(Enumerable.Range(topRow + 2, capHeight - 4), row => Assert.Equal(Color(plain, row), Color(inked, row)));

        static byte Color(PdfRasterImage image, int row) => image.Rgb[(row * image.Width + image.Width / 2) * 3];

        PdfRasterImage Render(bool showEdges)
        {
            view.SolarStudy = new([0, 0, 0, 4, 4, 4], 100, 0, 0, 0, 0, 0, 0, ShowEdges: showEdges);
            var page = new PdfDocument().AddPage(new PdfPageSize(200, 200));
            ShadedViewport.Render(page, document, view, 50, 60, 100);
            return Assert.IsType<PdfRasterImage>(Assert.Single(page.Images));
        }
    }

    [Fact]
    public void KeepSiteNearBuilding_KeepsEverythingWithoutABuildingExtent()
    {
        var site = Site(topography: new() { new() { (0, 0), (100, 0), (50, 50) } });

        SitePrinter.SiteContent kept = SheetComposer.KeepSiteNearBuilding(site, Building(5, 5, 5, 5));

        Assert.Same(site, kept);
    }
}
