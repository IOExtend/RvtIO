using System.Buffers.Binary;
using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Pdf;
using RvtIO.Print;
using Xunit;

namespace RvtIO.Tests;

public sealed class DetailAnnotationsTests
{
    [SkippableTheory]
    [InlineData(false, false, false, true)]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(false, false, true, true)]
    public void DrawSectionKeynotes_UsesSavedLeaderAndHonorsAnnotationVisibility(
        bool hidden, bool cropAnnotations, bool opaqueOverflow, bool drawn)
    {
        var font = PdfFonts.TryFind(out _) ?? throw new SkipException("No TrueType font was found on this machine.");
        const int viewId = 10, tagId = 20, symbolId = 30;
        var crop = new ViewCropFrame(0, 0, 0, [1, 0, 0], [0, 1, 0], [0, 0, 1], 0, 0, 2, 3, true);
        var view = new Element { Id = viewId, ViewCrop = crop, ViewAnnotationCropActive = cropAnnotations };
        var label = new TfBlockDeserializer.TitleBlockLabel(0, 0, 0, 0, 1, 1, 0,
            0.013, 0.036, 31, 0x2481, (int)BuiltInParameter.KEYNOTE_NUMBER, "", "");
        const string longNumber = "04.01-C0.001";
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [view],
            SectionKeynotes = new Dictionary<int, List<RevitFileInfo.SectionKeynote>>
            {
                [viewId] = [new(tagId, symbolId, opaqueOverflow ? longNumber : "04.01", "Masonry",
                    [3, 2, 0], [1, 2, 0], [.5, 1.5, 0])],
            },
            SectionKeynoteStyles = new Dictionary<int, RevitFileInfo.SectionKeynoteStyle>
            {
                [symbolId] = new(label, 10, [-.02, -.008, 0, .02, .008, 0]),
            },
            ViewHiddenElements = new Dictionary<int, HashSet<int>> { [viewId] = hidden ? [tagId] : [] },
            OpaqueSymbolLabelStyles = opaqueOverflow ? new HashSet<int> { label.AttrId } : null,
        });
        var page = new PdfDocument { Font = font }.AddPage(PdfPageSize.A3);

        DetailAnnotations.DrawSectionKeynotes(page, document, view, crop, 10, 0, 0, 0, 0);

        double start = 241.92;
        if (opaqueOverflow)
        {
            start = 259.2 - page.MeasureText(longNumber, 10 * 25.4 / 72) * 72 / 25.4 / 2;
            Assert.True(start < 241.92);
        }
        string firstLeg = FormattableString.Invariant($"{start:0.####} 172.8 m 86.4 172.8 l S");
        Assert.Equal(drawn, page.Content.Contains(firstLeg, StringComparison.Ordinal));
        Assert.Equal(drawn, page.Content.Contains("86.4 172.8 m 43.2 129.6 l S", StringComparison.Ordinal));
        Assert.Equal(drawn, page.Content.Contains(" re S", StringComparison.Ordinal));
        Assert.Equal(drawn, page.Content.Contains(" Tj", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("4", "A105", true, true, false)]
    [InlineData("Д-1", "A105", false, true, false)]
    [InlineData("4", "Лист-1", true, false, false)]
    [InlineData("Д-1", "Лист-1", false, false, false)]
    [InlineData("4", "A105", true, true, true)]
    public void DrawCallouts_WithoutAFontWritesOnlyTextTheStandardFontHolds(
        string detailNumber, string sheetNumber, bool detailDrawn, bool sheetDrawn, bool bent)
    {
        const int sheetId = 10, parentId = 20, childId = 30, typeId = 31, tagId = 32, headId = 33, viewportId = 40;
        var parentCrop = new ViewCropFrame(0, 0, 0, [1, 0, 0], [0, 1, 0], [0, 0, 1], 0, 0, 100, 100, true);
        var childCrop = parentCrop with { X0 = 10, Y0 = 10, X1 = 20, Y1 = 20 };
        var sheet = new Element { Id = sheetId, Parameters = { Param(BuiltInParameter.SHEET_NUMBER, sheetNumber, StorageType.String) } };
        var parent = new Element { Id = parentId, ViewCrop = parentCrop };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements =
            {
                sheet, parent,
                new Element
                {
                    Id = childId, TypeId = typeId, ViewCrop = childCrop,
                    SectionCallout = (parentId, bent ? [30, 17, 0] : [30, 30, 0], bent ? [25, 15, 0] : null),
                },
                new Element { Id = typeId, Parameters = { Param(BuiltInParameter.CALLOUT_TAG, tagId, StorageType.ElementId) } },
                new Element
                {
                    Id = tagId,
                    Parameters =
                    {
                        Param(BuiltInParameter.CALLOUT_CORNER_SHEET_RADIUS, 0.01, StorageType.Double),
                        Param(BuiltInParameter.CALLOUT_ATTR_HEAD_TAG, headId, StorageType.ElementId),
                    },
                },
                new Element { Id = headId, FamilyName = "M_Callout Head", BoundingBox = [0, 0, 0, 0.02, 0.02, 0] },
                new Element
                {
                    Id = viewportId, ViewportViewId = childId, SerializedOwnerDbViewId = sheetId,
                    Parameters = { Param(BuiltInParameter.VIEWPORT_DETAIL_NUMBER, detailNumber, StorageType.String) },
                },
            },
        });
        var page = new PdfDocument().AddPage(PdfPageSize.A3);

        // The standard PDF font holds printable ASCII only: text outside it is left out instead of throwing.
        DetailAnnotations.DrawCallouts(page, document, parent, parentCrop, 50, 150, 350);

        Assert.Contains("q 1 J 1 j", page.Content);
        Assert.Equal(detailDrawn, page.Content.Contains($"({detailNumber}) Tj", StringComparison.Ordinal));
        Assert.Equal(sheetDrawn, page.Content.Contains($"({sheetNumber}) Tj", StringComparison.Ordinal));
        if (bent)
        {
            Assert.Contains($"{Point(20, 15)} m {Point(25, 15)} l S", page.Content);
            Assert.Contains($"{Point(25, 15)} m {Point(30, 17)} l S", page.Content);
        }

        static string Point(double x, double y) => FormattableString.Invariant(
            $"{150 * 72 / 25.4 + x * 864 / 50:0.####} {350 * 72 / 25.4 + y * 864 / 50:0.####}");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DrawCallouts_UsesTheOwningSheetAndTheModelCalloutOrder(bool hideLater)
    {
        const int parentId = 20, typeId = 31, tagId = 32, headId = 33;
        var parentCrop = new ViewCropFrame(0, 0, 0, [1, 0, 0], [0, 1, 0], [0, 0, 1], 0, 0, 100, 100, true);
        var parent = new Element { Id = parentId, ViewCrop = parentCrop };
        var childCrop = parentCrop with { X0 = 10, Y0 = 10, X1 = 20, Y1 = 20 };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements =
            {
                parent,
                new Element { Id = 10, Parameters = { Param(BuiltInParameter.SHEET_NUMBER, "S201", StorageType.String) } },
                new Element { Id = 11, Parameters = { Param(BuiltInParameter.SHEET_NUMBER, "S001", StorageType.String) } },
                Child(30, 100), Child(34, 101),
                new Element { Id = typeId, Parameters = { Param(BuiltInParameter.CALLOUT_TAG, tagId, StorageType.ElementId) } },
                new Element
                {
                    Id = tagId, Parameters =
                    {
                        Param(BuiltInParameter.CALLOUT_CORNER_SHEET_RADIUS, 0.01, StorageType.Double),
                        Param(BuiltInParameter.CALLOUT_ATTR_HEAD_TAG, headId, StorageType.ElementId),
                    },
                },
                new Element { Id = headId, FamilyName = "Renamed head", BoundingBox = [-0.01, -0.01, 0, 0.01, 0.01, 0] },
                Placement(40, 34, 11), Placement(41, 30, 10),
            },
            CircularCalloutHeads = new HashSet<int> { headId },
            ViewHiddenElements = new Dictionary<int, HashSet<int>> { [parentId] = hideLater ? [101] : [] },
        });
        var page = new PdfDocument().AddPage(PdfPageSize.A3);

        DetailAnnotations.DrawCallouts(page, document, parent, parentCrop, 50, 150, 350);

        int first = page.Content.IndexOf("(S201) Tj", StringComparison.Ordinal);
        int later = page.Content.IndexOf("(S001) Tj", StringComparison.Ordinal);
        Assert.True(first >= 0);
        Assert.True(hideLater ? later == -1 : later > first);

        Element Child(int id, int viewer) => new()
        {
            Id = id, TypeId = typeId, ViewCrop = childCrop, SectionViewerId = viewer,
            SectionCallout = (parentId, [30, 30, 0], null),
        };

        static Element Placement(int id, int child, int sheet) => new()
        {
            Id = id, ViewportViewId = child, SerializedOwnerDbViewId = sheet,
            Parameters = { Param(BuiltInParameter.VIEWPORT_DETAIL_NUMBER, "3", StorageType.String) },
        };
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DrawCallouts_UsesTheReferenceMarkerBoundaryAndTheDraftingViewport(bool hidden)
    {
        const int parentId = 20, draftingId = 30, typeId = 31, tagId = 32, headId = 33, markerId = 34, sheetId = 10;
        var crop = new ViewCropFrame(0, 0, 0, [1, 0, 0], [0, 1, 0], [0, 0, 1], 0, 0, 100, 100, true);
        var parent = new Element { Id = parentId, ViewCrop = crop };
        var reference = crop with { X0 = 10, Y0 = 10, X1 = 20, Y1 = 20 };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements =
            {
                parent, new Element { Id = draftingId, TypeId = typeId },
                new Element
                {
                    Id = markerId, SerializedOwnerDbViewId = parentId,
                    ReferenceCallout = (parentId, draftingId, reference, [30, 17, 0], [25, 15, 0]),
                },
                new Element { Id = typeId, Parameters = { Param(BuiltInParameter.CALLOUT_TAG, tagId, StorageType.ElementId) } },
                new Element
                {
                    Id = tagId,
                    Parameters =
                    {
                        Param(BuiltInParameter.CALLOUT_CORNER_SHEET_RADIUS, 0.01, StorageType.Double),
                        Param(BuiltInParameter.CALLOUT_ATTR_HEAD_TAG, headId, StorageType.ElementId),
                    },
                },
                new Element { Id = headId, FamilyName = "M_Callout Head", BoundingBox = [0, 0, 0, 0.02, 0.02, 0] },
                new Element { Id = sheetId, Parameters = { Param(BuiltInParameter.SHEET_NUMBER, "A2", StorageType.String) } },
                new Element
                {
                    Id = 40, ViewportViewId = draftingId, SerializedOwnerDbViewId = sheetId,
                    Parameters = { Param(BuiltInParameter.VIEWPORT_DETAIL_NUMBER, "5", StorageType.String) },
                },
            },
            ViewHiddenElements = new Dictionary<int, HashSet<int>> { [parentId] = hidden ? [markerId] : [] },
        });
        var page = new PdfDocument().AddPage(PdfPageSize.A3);

        DetailAnnotations.DrawCallouts(page, document, parent, crop, 50, 150, 350);

        Assert.Equal(!hidden, page.Content.Contains("q 1 J 1 j", StringComparison.Ordinal));
        Assert.Equal(!hidden, page.Content.Contains("(5) Tj", StringComparison.Ordinal));
        Assert.Equal(!hidden, page.Content.Contains("(A2) Tj", StringComparison.Ordinal));
    }

    private static Parameter Param(BuiltInParameter id, object value, StorageType storage) =>
        new() { Id = (int)id, Definition = new() { Id = (int)id }, StorageType = storage, Value = value };

    [Fact]
    public void LinePattern_ExpandsStoredDotsToTheRequestedPaperLength()
    {
        const int category = (int)BuiltInCategory.OST_CalloutBoundary;
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)> { [1] = (category, -1, 1, 7, 0, 2) },
            LinePatterns = new Dictionary<int, (string, List<(double, int)>)>
            {
                [2] = ("Dash dot", [(18 / 864d, 0), (13.5 / 864d, 1), (0, 2), (13.5 / 864d, 1)]),
            },
        });

        Assert.True(LinePatterns.TryGetDashes(document, category, out var callout, minimumDotPoints: 1.5));
        Assert.Equal(new[] { 18d, 13.5, 1.5, 13.5 }, callout);
        Assert.True(LinePatterns.TryGetDashes(document, category, out var ordinary));
        Assert.Equal(new[] { 18d, 13.5, 0.1, 13.5 }, ordinary);
    }

    [Theory]
    [InlineData(BuiltInCategory.OST_Floors, 0, 2)]
    [InlineData(BuiltInCategory.OST_Floors, 10, 0)]
    [InlineData(BuiltInCategory.OST_Ceilings, 0, 2)]
    [InlineData(BuiltInCategory.OST_Ceilings, 10, 0)]
    public void ClosedHostCutHatches_UseStoredHorizontalLayersInARectangularCut(BuiltInCategory category,
        double skew, int expectedCount)
    {
        var host = new Element { Id = 1, TypeId = 2, CategoryId = (int)category };
        var type = new Element
        {
            Id = 2,
            SerializedHostTypeLayers =
            [
                new(BitConverter.DoubleToInt64Bits(0.25), 1, -1, 10, -1, 0, 1),
                new(BitConverter.DoubleToInt64Bits(0.75), 1, -1, 20, -1, 1, 1),
            ],
        };
        var doc = RvtDocument.FromInfo(new RevitFileInfo { Elements = { host, type } });
        var surface = new TfBlockDeserializer.PatternGrid(0, 0, 0, 0, 0.01, [0.004, 0.002], 0);
        var core = surface with { Angle = Math.PI / 4 };
        doc.RawData.MaterialPatterns = new Dictionary<int, (int, int, int?)>
            { [10] = (100, -1, null), [20] = (200, -1, null) };
        doc.RawData.FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
            { [100] = ("Surface", [surface]), [200] = ("Core", [core]) };
        var fills = new List<DetailAnnotations.LayerHatch>();

        var boundaries = new List<DetailAnnotations.LayerBoundary>();

        DetailAnnotations.AddClosedHostCutHatches(fills, doc, host,
            [(0, 0), (1000, 0), (1000, 304.8 + skew), (0, 304.8)],
            [1, 0, 0], [0, 0, 1], [5, 0, 2], boundaries);

        Assert.Equal(expectedCount, fills.Count);
        if (expectedCount == 0)
        {
            Assert.Empty(boundaries);
            return;
        }
        var boundary = Assert.Single(boundaries);
        Assert.Equal((int)category, boundary.CategoryId);
        Assert.Equal(0, boundary.Start.X, 6);
        Assert.Equal(1000, boundary.End.X, 6);
        Assert.Equal(228.6, boundary.Start.Y, 6);
        Assert.Equal(228.6, boundary.End.Y, 6);
        Assert.Same(surface, Assert.Single(fills[0].Grids));
        Assert.Equal(228.6, fills[0].Polygon.Min(p => p.Y), 6);
        Assert.Same(core, Assert.Single(fills[1].Grids));
        Assert.Equal(228.6, fills[1].Polygon.Max(p => p.Y), 6);
        Assert.All(fills, fill => Assert.Equal((1524.0, 609.6), (fill.AnchorX, fill.AnchorY)));
    }

    [Theory]
    [InlineData(0, 2, 228.6)]
    [InlineData(null, 0, 0)]
    public void ClosedHostCutHatches_GiveAFloorsVariableLayerWhatTheFixedLayersLeave(int? variable, int expectedCount,
        double boundaryY)
    {
        var host = new Element { Id = 1, TypeId = 2, CategoryId = (int)BuiltInCategory.OST_Floors };
        var type = new Element
        {
            Id = 2,
            SerializedVariableLayerIndex = variable,
            SerializedHostTypeLayers =
            [
                new(BitConverter.DoubleToInt64Bits(0.25), 1, -1, 10, -1, 0, 1),
                new(BitConverter.DoubleToInt64Bits(0.75), 1, -1, 20, -1, 1, 1),
            ],
        };
        var doc = RvtDocument.FromInfo(new RevitFileInfo { Elements = { host, type } });
        var grid = new TfBlockDeserializer.PatternGrid(0, 0, 0, 0, 0.01, [0.004, 0.002], 0);
        doc.RawData.MaterialPatterns = new Dictionary<int, (int, int, int?)>
            { [10] = (100, -1, null), [20] = (200, -1, null) };
        doc.RawData.FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
            { [100] = ("Surface", [grid]), [200] = ("Core", [grid]) };
        var fills = new List<DetailAnnotations.LayerHatch>();
        var boundaries = new List<DetailAnnotations.LayerBoundary>();

        // The cut is 100 mm thicker than the stored layers add up to, as a tapered insulation makes it.
        DetailAnnotations.AddClosedHostCutHatches(fills, doc, host,
            [(0, 0), (1000, 0), (1000, 404.8), (0, 404.8)], [1, 0, 0], [0, 0, 1], [5, 0, 2], boundaries);

        Assert.Equal(expectedCount, fills.Count);
        if (expectedCount == 0)
        {
            Assert.Empty(boundaries);
            return;
        }
        var boundary = Assert.Single(boundaries);
        Assert.Equal(boundaryY, boundary.Start.Y, 6);
        Assert.Equal(boundaryY, boundary.End.Y, 6);
        Assert.Equal(boundaryY, fills[0].Polygon.Min(p => p.Y), 6);
        Assert.Equal(404.8, fills[0].Polygon.Max(p => p.Y), 6);
        Assert.Equal(boundaryY, fills[1].Polygon.Max(p => p.Y), 6);
        Assert.Equal(0, fills[1].Polygon.Min(p => p.Y), 6);
    }

    [Fact]
    public void WallMaterialBandsUseTheClosedCutAtAnAngledJunction()
    {
        var wall = new Element
        {
            Id = 1, TypeId = 2, CategoryId = (int)BuiltInCategory.OST_Walls, SerializedWallFlipped = true,
            Location = new LocationCurve { StartPoint = [0, 0, 0], EndPoint = [1, 0, 0], Direction = [1, 0, 0] },
        };
        var type = new Element
        {
            Id = 2,
            SerializedHostTypeLayers =
            [
                new(BitConverter.DoubleToInt64Bits(0.25), 1, -1, 10, -1, 0, 1),
                new(BitConverter.DoubleToInt64Bits(0.75), 1, -1, 20, -1, 1, 1),
            ],
        };
        var doc = RvtDocument.FromInfo(new RevitFileInfo { Elements = { wall, type } });
        var grid = new TfBlockDeserializer.PatternGrid(0, 0, 0, 0, 0.01, [], 0);
        doc.RawData.MaterialPatterns = new Dictionary<int, (int, int, int?)> { [10] = (100, -1, null) };
        doc.RawData.FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
            { [100] = ("Finish", [grid]) };
        var fills = new List<DetailAnnotations.LayerHatch>();
        var boundaries = new List<DetailAnnotations.LayerBoundary>();

        DetailAnnotations.AddLayerHatches(fills, doc, wall, [(0, 0, 0, 600), (304.8, 0, 304.8, 800)],
            [0, 1, 0], [0, 0, 1], [0, 0, 0], boundaries, [[(0, 0), (304.8, 0), (304.8, 800), (0, 600)]]);

        var boundary = Assert.Single(boundaries);
        Assert.Equal(76.2, boundary.Start.X, 6);
        Assert.Equal(76.2, boundary.End.X, 6);
        Assert.Equal(0, Math.Min(boundary.Start.Y, boundary.End.Y), 6);
        Assert.Equal(650, Math.Max(boundary.Start.Y, boundary.End.Y), 6);
        Assert.Equal(650, Assert.Single(fills).Polygon.Max(p => p.Y), 6);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LayerHatches_TakeTheCutPatternColorOfEachLayerMaterial(bool halftone)
    {
        var wall = new Element
        {
            Id = 1, TypeId = 2, CategoryId = (int)BuiltInCategory.OST_Walls, SerializedWallFlipped = true,
            Location = new LocationCurve { StartPoint = [0, 0, 0], EndPoint = [1, 0, 0], Direction = [1, 0, 0] },
        };
        var type = new Element
        {
            Id = 2,
            SerializedHostTypeLayers =
            [
                new(BitConverter.DoubleToInt64Bits(0.25), 1, -1, 10, -1, 0, 1),
                new(BitConverter.DoubleToInt64Bits(0.75), 1, -1, 20, -1, 1, 1),
            ],
        };
        var doc = RvtDocument.FromInfo(new RevitFileInfo { Elements = { wall, type } });
        var grid = new TfBlockDeserializer.PatternGrid(0, 0, 0, 0, 0.01, [], 0);
        doc.RawData.MaterialPatterns = new Dictionary<int, (int, int, int?)>
            { [10] = (100, -1, null), [20] = (100, -1, null) };
        // The first material names a red pattern, the second none, which is black.
        doc.RawData.MaterialCutPatternColors = new Dictionary<int, int> { [10] = 0x0000ff, [20] = 0 };
        doc.RawData.FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
            { [100] = ("Finish", [grid]) };
        var fills = new List<DetailAnnotations.LayerHatch>();

        DetailAnnotations.AddLayerHatches(fills, doc, wall, [(0, 0, 0, 600), (304.8, 0, 304.8, 600)],
            [0, 1, 0], [0, 0, 1], [0, 0, 0], null, [[(0, 0), (304.8, 0), (304.8, 600), (0, 600)]],
            halftone: halftone);

        Assert.Equal(2, fills.Count);
        Assert.Equal(halftone ? new PdfColor(1, 2d / 3, 2d / 3) : new PdfColor(1, 0, 0), fills[0].Color);
        Assert.Equal(halftone ? new PdfColor(2d / 3, 2d / 3, 2d / 3) : null, fills[1].Color);
    }

    [Fact]
    public void ContinuousDraftingGrid_InksOnlyTheUnionOfClippedSpans()
    {
        List<(double X, double Y)> first = [(0, 0.5), (4, 0.5), (4, 1.5), (0, 1.5)];
        List<(double X, double Y)> second = [(2, 0.5), (6, 0.5), (6, 1.5), (2, 1.5)];
        TfBlockDeserializer.PatternGrid[] grids = [new(0, 0, 0, 0, 1 / 304.8, [], 0)];

        Assert.Empty(FillHatch.Strokes([first, second], grids, 0, 0));
        var stroke = Assert.Single(FillHatch.Strokes([first, second], grids, 0, 0, continuousLines: true));
        Assert.Equal((0d, 1d, 6d, 1d), stroke);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BattInsulation_UsesStoredWidthAndStaysWithinAuthoredEnds(bool mirrored)
    {
        var strokes = DetailAnnotations.BattInsulation(10, 20, 45, 20, 12, mirrored).ToArray();
        var points = strokes.SelectMany(s => new[] { (s.X1, s.Y1), (s.X2, s.Y2) }).ToArray();
        Assert.Equal(10, points.Min(p => p.Item1), 6);
        Assert.Equal(45, points.Max(p => p.Item1), 6);
        Assert.Equal(14, points.Min(p => p.Item2), 6);
        Assert.Equal(26, points.Max(p => p.Item2), 6);
        Assert.Contains(points, p => p.Item1 == 12 && p.Item2 == (mirrored ? 26 : 14));
        Assert.Empty(DetailAnnotations.BattInsulation(0, 0, 0, 0, 12, mirrored));
    }

    [Theory]
    [InlineData(10, false, false, true)]
    [InlineData(11, false, false, false)]
    [InlineData(10, true, false, false)]
    [InlineData(10, false, true, false)]
    public void DrawPlanBreakLines_UsesItsViewsPlacedSymbolAndMasksBeforeDrawing(
        int viewId, bool hideInstance, bool hideCategory, bool drawn)
    {
        const int owner = 10, instance = 20, symbol = 30;
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements =
            [
                new Element { Id = owner },
                new Element
                {
                    Id = instance,
                    FamilyName = "M_Break Line",
                    SerializedOwnerDbViewId = owner,
                    Transform = new InstanceTransform
                    {
                        SymbolId = symbol, Origin = [1, 2, 0], BasisX = [1, 0, 0], BasisY = [0, 1, 0],
                    },
                },
                new Element { Id = symbol, DetailBreak = new([(-1, 0), (0, 0.5), (1, 0)], 1) },
            ],
            ViewHiddenElements = new Dictionary<int, HashSet<int>> { [owner] = hideInstance ? [instance] : [] },
            ViewHiddenCategories = new Dictionary<int, HashSet<int>>
            {
                [owner] = hideCategory ? [(int)BuiltInCategory.OST_DetailComponents] : [],
            },
        });
        var page = new PdfDocument().AddPage(PdfPageSize.A3);

        DetailAnnotations.DrawPlanBreakLines(page, document, viewId, 100, 10, 20, 304.8, 609.6);

        if (!drawn)
        {
            Assert.Empty(page.Content);
            return;
        }

        Assert.StartsWith("1 1 1 rg", page.Content, StringComparison.Ordinal);
        Assert.Contains("36.9865 65.3329 l 19.7065 65.3329 l h f", page.Content, StringComparison.Ordinal);
        Assert.EndsWith("19.7065 56.6929 m 28.3465 61.0129 l 36.9865 56.6929 l S\n",
            page.Content, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(-0.5, -0.1)]
    [InlineData(0.7, 0.1)]
    public void BreakReferencePlanes_UseTheStretchedOutlineAndMaskSide(double maskY, double tipY)
    {
        const int stride = 105;
        var data = new byte[20 * stride];
        for (int plane = 0; plane < 20; plane++) data[plane * stride + 32] = 1;
        Set(0, -.85, 0); Set(2, .64, 0);
        Set(14, -.2, 0); Set(15, .2, 0);
        Set(19, -.1, 0); Set(18, .1, 0);
        Set(13, 0, maskY); Set(16, 0, tipY); Set(17, 0, -tipY);

        var profile = TfBlockDeserializer.ReadBreakReferencePlanes(data);
        Assert.NotNull(profile);
        Assert.Equal(maskY, profile.MaskY);
        Assert.Equal(new[] { (-.85, 0d), (-.2, 0d), (-.1, tipY), (.1, -tipY), (.2, 0d), (.64, 0d) }, profile.Line);
        Assert.Null(TfBlockDeserializer.ReadBreakReferencePlanes(data.AsSpan(0, data.Length - 1)));

        void Set(int plane, double x, double y)
        {
            BinaryPrimitives.WriteDoubleLittleEndian(data.AsSpan(plane * stride + 33), x);
            BinaryPrimitives.WriteDoubleLittleEndian(data.AsSpan(plane * stride + 41), y);
        }
    }
}
