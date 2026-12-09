using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Pdf;
using RvtIO.Print;
using Xunit;

namespace RvtIO.Tests;

public class FilledRegionPrintTests
{
    [Fact]
    public void ClosedRings_ConnectsReversedEdgesAndPreservesTheHole()
    {
        var rings = FilledRegions.ClosedRings([
            ((0, 0), (4, 0)), ((1, 1), (2, 1)), ((4, 4), (4, 0)), ((2, 2), (1, 2)),
            ((4, 4), (0, 4)), ((1, 2), (1, 1)), ((0, 0), (0, 4)), ((2, 1), (2, 2)),
        ]);
        Assert.NotNull(rings);
        Assert.Equal(2, rings.Count);
        Assert.Equal(new[] { (0d, 0d), (4d, 0d), (4d, 4d), (0d, 4d) }, rings[0]);
        Assert.Equal(new[] { (1d, 1d), (2d, 1d), (2d, 2d), (1d, 2d) }, rings[1]);
    }

    [Fact]
    public void ClosedRings_RejectsAnOpenProfile()
    {
        Assert.Null(FilledRegions.ClosedRings([
            ((0, 0), (4, 0)), ((4, 0), (4, 4)), ((4, 4), (0, 4)),
        ]));
    }

    [Fact]
    public void Draw_RepeatsAMaskedDetailUsingItsSavedLocalStep()
    {
        var view = new Element
        {
            Id = 5, ViewOrigin = [0, 0, 0], ViewHorizontalDirection = [0, -1, 0],
            ViewVerticalDirection = [0, 0, 1],
        };
        var detail = new Element
        {
            Id = 6, SerializedOwnerDbViewId = view.Id,
            RepeatingDetail = new(new(7, 2, [0, 0, -1, -1, 0, 0, 0, 1, 0, 0, 0, 0], [0, 2, 0]),
                [new([[[0, 0, 0], [1, 0, 0], [0, 1, 0]]], -1, 0, 0, Masking: true)]),
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [view, detail],
            FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>(),
        });
        var page = new PdfDocument().AddPage(PdfPageSize.A4);
        FilledRegions.Draw(page, document, view, 304.8, 10, 12, 0, 0);

        Assert.Contains("28.3465 34.0157 m", page.Content);
        Assert.Contains("28.3465 39.685 m", page.Content);
        Assert.Equal(2, page.Content.Split("f*\n").Length - 1);
    }

    [Fact]
    public void Draw_PlacesSolidDetailFillsAndUsesTheirSymbolStyle()
    {
        var view = new Element
        {
            Id = 5, ViewOrigin = [8, 12, 4], ViewHorizontalDirection = [0, -1, 0],
            ViewVerticalDirection = [0, 0, 1],
        };
        Element Detail(int id) => new()
        {
            Id = id, SerializedOwnerDbViewId = view.Id,
            Transform = new()
            {
                Origin = [8, 12, 4], BasisX = [0, 0, 1], BasisY = [0, 1, 0], BasisZ = [-1, 0, 0],
            },
            DetailSymbolFills = [new([[[0, 0, 0], [1, 0, 0], [0, 1, 0]]], 7, 101,
                GRepParserV2.DetailColorFromStyle)],
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [view, Detail(9), Detail(10)],
            ViewHiddenElements = new Dictionary<int, HashSet<int>> { [view.Id] = [10] },
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)> { [101] = (100, -1, 1, 1, 255, -1) },
            FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)> { [7] = ("Solid", []) },
        });
        var page = new PdfDocument().AddPage(PdfPageSize.A4);
        FilledRegions.Draw(page, document, view, 304.8, 10, 12, -12 * 304.8, 4 * 304.8);

        Assert.Contains("1 0 0 rg", page.Content);
        Assert.Contains("28.3465 34.0157 m 28.3465 36.8504 l 25.5118 34.0157 l", page.Content);
        Assert.Equal(1, page.Content.Split("f*\n").Length - 1);
    }

    [Fact]
    public void Draw_UsesViewOriginAndDrawsOnlyTheVisibleOwnedRegion()
    {
        var view = new Element
        {
            Id = 5, ViewOrigin = [8, 12, 4], ViewHorizontalDirection = [0, -1, 0],
            ViewVerticalDirection = [0, 0, 1],
        };
        var type = new Element { Id = 6, FilledRegionStyle = (7, -1, 0, 100, true) };
        Element Region(int id, int owner) => new()
        {
            Id = id, SerializedOwnerDbViewId = owner, TypeId = type.Id,
            FilledRegionSketch = new(id, [
                new([8, 12, 4], [8, 10, 4], -1),
                new([8, 10, 4], [8, 10, 6], -1),
                new([8, 10, 6], [8, 12, 6], -1),
                new([8, 12, 6], [8, 12, 4], -1),
            ]),
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [view, type, Region(9, view.Id), Region(10, view.Id), Region(11, 99)],
            ViewHiddenElements = new Dictionary<int, HashSet<int>> { [view.Id] = [10] },
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)> { [101] = (100, -1, 1, 1, 0, -1) },
            FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
            {
                [7] = ("Horizontal", [new(0, 0, 0, 0, 3 / 304.8, [], Target: 0)]),
            },
        });
        var pdf = new PdfDocument();
        var page = pdf.AddPage(PdfPageSize.A4);
        FilledRegions.Draw(page, document, view, 10, 20, 30, -12 * 304.8, 4 * 304.8,
            crop: (-12 * 304.8, 4 * 304.8, -10 * 304.8, 6 * 304.8),
            breaks: [new([], [(0, 4 * 304.8), (0, 6 * 304.8), (-11 * 304.8, 6 * 304.8)])]);

        var pattern = Assert.Single(pdf.LinePatterns);
        Assert.Equal(20, pattern.X, 8);
        Assert.Equal(30, pattern.Y, 8);
        Assert.Equal(3, pattern.Spacing, 8);
        Assert.Equal(1, page.Content.Split(" scn\n").Length - 1);
        Assert.Contains("W* n\n", page.Content);
        Assert.Contains("f*\n", page.Content);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Draw_PaintsPlacedDetailMaskPatternAndOutlineUnlessHandledAsABreak(bool alreadyDrawn)
    {
        var view = new Element
        {
            Id = 5, ViewOrigin = [0, 0, 0],
            ViewHorizontalDirection = [0, 1, 0], ViewVerticalDirection = [0, 0, 1],
        };
        var detail = new Element
        {
            Id = 6,
            SerializedOwnerDbViewId = view.Id,
            Transform = new() { Origin = [0, 0, 0], BasisX = [0, 1, 0], BasisY = [0, 0, 1], BasisZ = [1, 0, 0] },
            DetailSymbolFills = [new([[[0, 0, 0], [1, 0, 0], [0, 1, 0]]], 7, 100, 0,
                Masking: true, Outline: [new([0, 0, 0], [1, 0, 0], 101)])],
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [view, detail],
            FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
            {
                [7] = ("Horizontal", [new(0, 0, 0, 0, 3 / 304.8, [], Target: 0)]),
            },
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)> { [101] = (100, -1, 1, 1, 255, -3000010) },
            PenWidthTable = (new Dictionary<int, double[]> { [10] = [0.5 / 864d] }, []),
        });
        var pdf = new PdfDocument();
        var page = pdf.AddPage(PdfPageSize.A4);

        FilledRegions.Draw(page, document, view, 10, 20, 30, 0, 0,
            breaks: alreadyDrawn ? [new([], [], ElementId: detail.Id)] : null);

        if (alreadyDrawn)
        {
            Assert.Empty(pdf.LinePatterns);
            Assert.Equal("", page.Content);
            return;
        }
        Assert.Single(pdf.LinePatterns);
        Assert.Contains("1 1 1 rg", page.Content);
        Assert.Contains("1 0 0 RG", page.Content);
        Assert.True(page.Content.IndexOf(" scn\n", StringComparison.Ordinal) < page.Content.IndexOf("1 0 0 RG", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("shown", true)]
    [InlineData("invisible lines", false)]
    [InlineData("hidden subcategory", false)]
    public void Draw_FollowsTheLineStyleOfAFilledFaceOutline(string variant, bool outlined)
    {
        var view = new Element
        {
            Id = 5, ViewOrigin = [0, 0, 0],
            ViewHorizontalDirection = [1, 0, 0], ViewVerticalDirection = [0, 1, 0],
        };
        var detail = new Element
        {
            Id = 6,
            SerializedOwnerDbViewId = view.Id,
            Transform = new() { Origin = [0, 0, 0], BasisX = [1, 0, 0], BasisY = [0, 1, 0], BasisZ = [0, 0, 1] },
            DetailSymbolFills = [new([[[0, 0, 0], [1, 0, 0], [0, 1, 0]]], 7, 100, 0,
                Outline: [new([0, 0, 0], [1, 0, 0], 101)])],
        };
        int category = variant == "invisible lines" ? (int)BuiltIns.BuiltInCategory.OST_InvisibleLines : 100;
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [view, detail],
            FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)> { [7] = ("Solid", []) },
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)> { [101] = (category, -1, 1, 1, 255, -3000010) },
            ViewHiddenCategories = variant == "hidden subcategory"
                ? new Dictionary<int, HashSet<int>> { [view.Id] = [100] } : null,
            PenWidthTable = (new Dictionary<int, double[]> { [10] = [0.5 / 864d] }, []),
        });
        var page = new PdfDocument().AddPage(PdfPageSize.A4);

        FilledRegions.Draw(page, document, view, 10, 20, 30, 0, 0);

        // The face keeps its black fill; its red outline is drawn only in a visible style.
        Assert.Contains("0 0 0 rg", page.Content);
        Assert.Equal(outlined, page.Content.Contains("1 0 0 RG", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("solid", true, false)]
    [InlineData("dashed", true, true)]
    [InlineData("dashed arc", true, true)]
    [InlineData("hidden subcategory", false, false)]
    [InlineData("invisible lines", false, false)]
    // A legend component has no transform of its own; its graphics bring their placement.
    [InlineData("own placement", true, false)]
    public void Draw_StrokesTheLinesOfADetailFamily(string variant, bool drawn, bool dashed)
    {
        var view = new Element
        {
            Id = 5, ViewOrigin = [0, 0, 0],
            ViewHorizontalDirection = [0, 1, 0], ViewVerticalDirection = [0, 0, 1],
        };
        // One chord of the arc is shorter than a dash, the whole arc is not.
        List<double[]> points = variant == "dashed arc"
            ? Enumerable.Range(0, 25).Select(i => new[]
                { 0.3 * Math.Cos(i * Math.PI / 48), 0.3 * Math.Sin(i * Math.PI / 48), 0 }).ToList()
            : [[0, 0, 0], [1, 0, 0]];
        var detail = new Element
        {
            Id = 6,
            SerializedOwnerDbViewId = view.Id,
            Transform = new() { Origin = [0, 0, 0], BasisX = [0, 1, 0], BasisY = [0, 0, 1], BasisZ = [1, 0, 0] },
            // A family of lines alone has no filled face.
            DetailSymbolLines = [new(points, 101)],
        };
        if (variant == "own placement") (detail.DetailSymbolPlacement, detail.Transform) = (detail.Transform, null);
        int category = variant == "invisible lines" ? (int)BuiltIns.BuiltInCategory.OST_InvisibleLines : 100;
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [view, detail],
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
            {
                [101] = (category, -1, 1, 1, 255, variant.StartsWith("dashed", StringComparison.Ordinal) ? 8 : -3000010),
            },
            FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>(),
            LinePatterns = new Dictionary<int, (string, List<(double, int)>)>
            {
                [8] = ("Dash", [(3 / 304.8, 0), (2 / 304.8, 1)]),
            },
            ViewHiddenCategories = variant == "hidden subcategory"
                ? new Dictionary<int, HashSet<int>> { [view.Id] = [100] } : null,
            PenWidthTable = (new Dictionary<int, double[]> { [10] = [0.5 / 864d] }, []),
        });
        var page = new PdfDocument().AddPage(PdfPageSize.A4);

        FilledRegions.Draw(page, document, view, 10, 20, 30, 0, 0);

        Assert.Equal(drawn, page.Content.Contains("1 0 0 RG", StringComparison.Ordinal));
        Assert.Equal(drawn, page.Content.Contains("q 1 J 1 j", StringComparison.Ordinal));
        // A solid curve sets an empty dash array first, a dashed one its pattern.
        Assert.Equal(drawn && !dashed, page.Content.Contains("1 j\n[] 0 d", StringComparison.Ordinal));
        if (dashed) Assert.Matches(@"1 j\n\[[0-9.]+ [0-9. ]+\] 0 d", page.Content);
    }
}
