using RvtIO.Pdf;
using Xunit;

namespace RvtIO.Tests;

/// <summary>An overlay of a page (<see cref="PdfPage.EndOverlay"/>) is written as a transparency group that darkens
/// the page, so the white of its projections leaves the earlier content visible, while its other white still covers
/// it.</summary>
public class PdfOverlayTests
{
    private static IReadOnlyList<(double X, double Y)> Square(double x) => [(x, 0), (x + 20, 0), (x + 20, 20), (x, 20)];

    private static void White(PdfPage page, double x = 0) => page.FillPolygons([Square(x)], new PdfColor(1, 1, 1));

    private static void Projection(PdfPage page)
    {
        page.BeginProjection();
        White(page);
        page.EndProjection();
    }

    [Fact]
    public void Overlay_IsAFormOfItsStretchThatThePagePaintsWithDarken()
    {
        var document = new PdfDocument();
        for (int i = 0; i < 2; i++)
        {
            var page = document.AddPage(PdfPageSize.A4);
            page.DrawLine(10, 10, 50, 10);
            var start = page.BeginOverlay();
            Projection(page);
            page.EndOverlay(start, over: true);
            page.DrawLine(10, 30, 50, 30);
        }

        var objects = PdfObjects.Write(document);

        var pages = Enumerable.Range(1, objects.Count).Select(id => objects[id])
            .Where(text => text.Contains("/Type /Page /Parent", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, pages.Count);
        var forms = new HashSet<int>();
        foreach (string page in pages)
        {
            Assert.Contains("/Darken << /Type /ExtGState /BM /Darken >>", page);
            Assert.Contains("/Group << /S /Transparency /CS /DeviceRGB >>", page);
            int formId = objects.Reference(page, "/Fm0");
            Assert.True(forms.Add(formId));
            string form = objects[formId];
            Assert.Contains("/Subtype /Form /BBox [0 0 595.2756 841.8898]", form);
            Assert.Contains("/Group << /S /Transparency /I true /CS /DeviceRGB >>", form);
            Assert.Contains("1 1 1 rg", form);
            Assert.DoesNotContain(" l S", form);
            string content = objects[objects.Reference(page, "/Contents")];
            Assert.Contains("q /Darken gs /Fm0 Do Q", content);
            Assert.DoesNotContain("1 1 1 rg", content);
            Assert.DoesNotContain("1 g\n", content);
            Assert.Equal(2, content.Split(" l S").Length - 1);
        }
    }

    [Fact]
    public void Overlay_PaintsItsCoveringWhiteUnderTheGroupInsideTheSameClips()
    {
        var document = new PdfDocument();
        var page = document.AddPage(PdfPageSize.A4);
        White(page, 100);
        var start = page.BeginOverlay();
        page.BeginClip(10, 10, 100, 100);
        page.BeginPolygonClip([Square(40)]);
        page.IntersectPolygonClip([Square(50)]);
        Projection(page);
        White(page, 30);
        page.EndClip();
        page.EndClip();
        page.DrawRectangle(60, 50, 5, 5, 0, 1);
        page.DrawPolyline(Square(70), 0.1, true, 1);
        page.DrawFilledCircle(80, 50, 3, 0.1, new PdfColor(1, 1, 1), new PdfColor(0, 0, 0));
        page.FillPolygonUnion([Square(90)], 0.5);
        page.CoverBelow([Square(130)], evenOdd: true);
        page.EndOverlay(start, over: true);

        string under = Assert.Single(page.Overlays).Under;
        string[] covers = under.Split(" Q\n", StringSplitOptions.RemoveEmptyEntries);

        // The white fills outside the projection and the covered region, in drawing order; neither the grey fill nor the
        // one before the stretch.
        Assert.Equal(5, covers.Length);
        // The fill at x = 30 mm, inside the rectangle clip and both polygon clips.
        Assert.StartsWith("q 28.3465 28.3465 283.4646 283.4646 re W n\n113.3858 0 m ", covers[0]);
        Assert.Equal(2, covers[0].Split("W* n\n").Length - 1);
        Assert.Contains("1 g\n85.0394 0 m ", covers[0]);
        Assert.All(covers.Skip(1), cover => Assert.StartsWith("q 1 g\n", cover));
        Assert.Contains(" re ", covers[1]);
        Assert.Contains("198.4252 0 m ", covers[2]);
        Assert.Contains(" c ", covers[3]);
        // The covered region is only under the group.
        Assert.Contains("368.5039 0 m ", covers[4]);
        Assert.EndsWith("f*", covers[4]);
        Assert.DoesNotContain("368.5039", page.Content);
        var objects = PdfObjects.Write(document);
        Assert.Contains(under + "q /Darken gs /Fm0 Do Q", objects[objects.IdOf("q /Darken gs /Fm0 Do Q")]);
    }

    [Fact]
    public void Overlay_BoxCoversThePageUnderAPaperFit()
    {
        var document = new PdfDocument();
        var page = document.AddPage(new PdfPageSize(100, 100));
        var start = page.BeginOverlay();
        Projection(page);
        page.EndOverlay(start, over: true);
        page.PaperFit = (0.5, 10, 20);

        var objects = PdfObjects.Write(document);

        // The content of the page is drawn at half size from (10, 20) points, so the page spans these of its units.
        double side = 100 * 72 / 25.4;
        string box = FormattableString.Invariant(
            $"/BBox [-20 -40 {Math.Round((side - 10) * 2, 4):0.####} {Math.Round((side - 20) * 2, 4):0.####}]");
        Assert.Contains(box, objects[objects.IdOf("/Subtype /Form")]);
    }

    [Fact]
    public void Overlay_IsMadeOnlyWhenAskedFor()
    {
        var page = new PdfDocument().AddPage(PdfPageSize.A4);
        var start = page.BeginOverlay();
        Projection(page);
        page.EndOverlay(start, over: false);

        Assert.Empty(page.Overlays);
    }

    [Fact]
    public void Overlay_NeedsAProjectionInItsStretch()
    {
        var document = new PdfDocument();
        var page = document.AddPage(PdfPageSize.A4);
        Projection(page);
        var start = page.BeginOverlay();
        White(page, 30);
        // A white fill without a ring that can be filled hides nothing.
        page.BeginProjection();
        page.FillPolygonUnion([], 1);
        page.EndProjection();
        page.DrawLine(10, 10, 50, 10);
        page.EndOverlay(start, over: true);

        var objects = PdfObjects.Write(document);

        Assert.Empty(page.Overlays);
        Assert.DoesNotContain("/Darken", objects[objects.IdOf("/Type /Page /Parent")]);
    }
}
