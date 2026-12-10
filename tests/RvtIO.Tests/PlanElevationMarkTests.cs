using System.Globalization;
using System.Text.RegularExpressions;
using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Pdf;
using RvtIO.Print;
using Xunit;

namespace RvtIO.Tests;

public class PlanElevationMarkTests
{
    private const double FeetToMillimetres = 304.8;

    [Theory]
    [InlineData(8, 8, false, 1)]
    [InlineData(8, 4, false, 0)]
    [InlineData(4095, 4, false, 1)]
    [InlineData(8, 4095, false, 1)]
    [InlineData(8, 8, true, 0)]
    public void Draw_ShowsTheMarksOfTheViewsOfItsDisciplineWhenElevationsAreShown(int planDiscipline,
        int elevationDiscipline, bool elevationsHidden, int expected)
    {
        var (document, plan) = Marked(planDiscipline, elevationDiscipline);
        if (elevationsHidden)
            document.RawData.ViewHiddenCategories = new Dictionary<int, HashSet<int>>
            {
                [plan.Id] = [(int)BuiltInCategory.OST_Elev],
            };
        var page = new PdfDocument().AddPage(PdfPageSize.A1.Landscape);

        PlanElevationMarks.Draw(page, document, plan, plan.ViewCrop!, 100, 200, 200);

        Assert.Equal(expected, page.Content.Split(" h B\n").Length - 1);
        Assert.Equal(expected, page.Content.Split(" h S\n").Length - 1);
    }

    [Fact]
    public void Draw_KeepsTheCircleOfAMarkerWithoutViews()
    {
        var (document, plan) = Marked(8, 4, []);
        var page = new PdfDocument().AddPage(PdfPageSize.A1.Landscape);

        PlanElevationMarks.Draw(page, document, plan, plan.ViewCrop!, 100, 200, 200);

        Assert.Equal(0, page.Content.Split(" h B\n").Length - 1);
        Assert.Equal(1, page.Content.Split(" h S\n").Length - 1);
    }

    [SkippableTheory]
    [InlineData("A1", 1)]
    [InlineData("A2", 0)]
    public void Draw_NamesTheSheetOnceAroundPointersWhoseViewsShareIt(string secondSheet, int named)
    {
        var font = PdfFonts.TryFind(out _) ?? throw new SkipException("No TrueType font was found on this machine.");
        var (document, plan) = Marked(1, 1, [(2, [0, 1, 0], "A1", "7"), (3, [1, 0, 0], secondSheet, "8")]);
        var page = new PdfDocument { Font = font }.AddPage(PdfPageSize.A1.Landscape);

        PlanElevationMarks.Draw(page, document, plan, plan.ViewCrop!, 100, 200, 200);

        Assert.Equal(2, page.Content.Split(" h B\n").Length - 1);
        Assert.Equal(1, page.Content.Split(" h S\n").Length - 1);
        Assert.Equal(named, Texts(page, font, "A1").Count);
        Assert.Empty(Texts(page, font, "A2"));
        Assert.Single(Texts(page, font, "7"));
        Assert.Single(Texts(page, font, "8"));
    }

    [SkippableFact]
    public void Draw_MirrorsTheLabelSidesOfTheFirstTwoSlotsAndTurnsTheCircleText()
    {
        var font = PdfFonts.TryFind(out _) ?? throw new SkipException("No TrueType font was found on this machine.");

        var slots = Enumerable.Range(0, 4)
            .Select(slot => Place(font, [(slot, [0, -1, 0], "A1", "7")], "7"))
            .ToList();
        // All pointers look down; the labels of the first two slots sit across the axis from those of the other two,
        // 1.88 mm to each side.
        Assert.Equal(3.76, (slots[0].X - slots[3].X) * 25.4 / 72, 2);
        Assert.Equal(3.76, (slots[1].X - slots[2].X) * 25.4 / 72, 2);
        Assert.All(slots, place => Assert.Equal(slots[0].Y, place.Y, 3));

        var bare = Place(font, [], "-");
        // The third slot looking up means the marker is turned a quarter turn: (0.4, -0.2) becomes (0.2, 0.4).
        var turned = Place(font, [(2, [0, 1, 0], null, null)], "-");
        Assert.Equal(-0.2, (turned.X - bare.X) * 25.4 / 72, 2);
        Assert.Equal(0.6, (turned.Y - bare.Y) * 25.4 / 72, 2);
    }

    [SkippableTheory]
    [InlineData(0, -1, 0)]
    [InlineData(1, 0, 1)]
    [InlineData(2, 1, 0)]
    [InlineData(3, 0, -1)]
    public void Draw_LeavesTheCircleTextInPlaceOnAMarkerThatIsNotTurned(int slot, double dx, double dy)
    {
        var font = PdfFonts.TryFind(out _) ?? throw new SkipException("No TrueType font was found on this machine.");

        var bare = Place(font, [], "-");
        var pointed = Place(font, [(slot, [dx, dy, 0], null, null)], "-");

        Assert.Equal(bare.X, pointed.X, 3);
        Assert.Equal(bare.Y, pointed.Y, 3);
    }

    [SkippableTheory]
    // The sideways axis of the first slot points left here, so the name is turned to read to the right.
    [InlineData(0, -1, @"[\d.]+ [\d.]+ Td")]
    // Here it points down, so the name is turned to read upwards.
    [InlineData(1, 0, @"-?0 1 -1 -?0 [\d.]+ [\d.]+ Tm")]
    public void Draw_TurnsAViewNameSoThatItNeverReadsUpsideDown(double dx, double dy, string placement)
    {
        var font = PdfFonts.TryFind(out _) ?? throw new SkipException("No TrueType font was found on this machine.");
        var (document, plan) = Marked(1, 1, [(0, [dx, dy, 0], null, null)]);
        var page = new PdfDocument { Font = font }.AddPage(PdfPageSize.A1.Landscape);

        PlanElevationMarks.Draw(page, document, plan, plan.ViewCrop!, 100, 200, 200);

        Assert.Matches($"Tf {placement} <{Glyphs(font, "North")}> Tj", page.Content);
    }

    [SkippableFact]
    public void Draw_NamesTheSheetOfTheShownViewsOnly()
    {
        var font = PdfFonts.TryFind(out _) ?? throw new SkipException("No TrueType font was found on this machine.");
        var (document, plan) = Marked(1, 1, [(2, [0, 1, 0], "A1", "7"), (3, [1, 0, 0], "A2", "8")]);
        // The plan hides the second elevation, so only the sheet of the first one is left to name.
        document.RawData.ViewHiddenElements = new Dictionary<int, HashSet<int>> { [plan.Id] = [601] };
        var page = new PdfDocument { Font = font }.AddPage(PdfPageSize.A1.Landscape);

        PlanElevationMarks.Draw(page, document, plan, plan.ViewCrop!, 100, 200, 200);

        Assert.Equal(1, page.Content.Split(" h B\n").Length - 1);
        Assert.Equal(1, page.Content.Split(" h S\n").Length - 1);
        Assert.Single(Texts(page, font, "A1"));
        Assert.Empty(Texts(page, font, "A2"));
        Assert.Empty(Texts(page, font, "8"));
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public void Draw_LimitsTheMarksByTheCropBoxOnlyWhenTheViewIsCropped(bool cropped, int expected)
    {
        var (document, plan) = Marked(1, 1);
        var page = new PdfDocument().AddPage(PdfPageSize.A1.Landscape);
        // The mark stands at (0, 0), outside this box.
        var box = plan.ViewCrop! with { X0 = 10, X1 = 20, Active = cropped };

        PlanElevationMarks.Draw(page, document, plan, box, 100, 200, 200);

        Assert.Equal(expected, page.Content.Split(" h B\n").Length - 1);
    }

    [Fact]
    public void Draw_EndsThePointerWhereItsSymbolEnds()
    {
        var (document, plan) = Marked(1, 1);
        var page = new PdfDocument().AddPage(PdfPageSize.A1.Landscape);

        PlanElevationMarks.Draw(page, document, plan, plan.ViewCrop!, 100, 200, 200);

        // The pointer looks up from (200, 200) mm and its symbol is 9.3 mm long.
        Assert.Contains(FormattableString.Invariant($"{200 * 72 / 25.4:0.####} {209.3 * 72 / 25.4:0.####} m"), page.Content);
    }

    private static (double X, double Y) Place(PdfTrueTypeFont font,
        (int, double[], string?, string?)[] pointers, string text)
    {
        var (document, plan) = Marked(1, 1, pointers);
        var page = new PdfDocument { Font = font }.AddPage(PdfPageSize.A1.Landscape);
        PlanElevationMarks.Draw(page, document, plan, plan.ViewCrop!, 100, 200, 200);
        return Texts(page, font, text)[0];
    }

    private static string Glyphs(PdfTrueTypeFont font, string text) =>
        string.Concat(text.Select(c => font.GlyphOf(c).ToString("X4", CultureInfo.InvariantCulture)));

    private static List<(double X, double Y)> Texts(PdfPage page, PdfTrueTypeFont font, string text)
    {
        return Regex.Matches(page.Content, $@"(\S+) (\S+) T[dm] <{Glyphs(font, text)}> Tj")
            .Select(match => (double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture),
                double.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture)))
            .ToList();
    }

    private static (RvtDocument Document, Element Plan) Marked(int planDiscipline, int elevationDiscipline,
        (int Slot, double[] Look, string? Sheet, string? Detail)[]? pointers = null)
    {
        pointers ??= [(1, [0, 1, 0], null, null)];
        var plan = new Element { Id = 400, CategoryId = (int)BuiltInCategory.OST_Views };
        Add(plan, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, planDiscipline);
        plan.ViewCrop = new(0, 0, 0, [1, 0, 0], [0, 1, 0], [0, 0, -1], -100, -100, 100, 100, false);
        var views = new List<Element>();
        var arrows = new List<RevitFileInfo.PlanElevationArrow>();
        for (int i = 0; i < pointers.Length; i++)
        {
            var (slot, look, sheetNumber, detail) = pointers[i];
            var elevation = new Element { Id = 600 + i, CategoryId = (int)BuiltInCategory.OST_Views, ViewDirection = look };
            Add(elevation, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, elevationDiscipline);
            Add(elevation, BuiltInParameter.VIEW_NAME, StorageType.String, "North");
            elevation.ViewCrop = new(0, 0, 0, [1, 0, 0], [0, 0, 1], [0, 1, 0], -10, -10, 10, 10, false);
            views.Add(elevation);
            arrows.Add(new(slot, 801 + i, elevation.Id, 701, 0));
            // An element that names the view but is on no sheet comes before the viewport.
            views.Add(new Element { Id = 940 + i, ViewportViewId = elevation.Id });
            if (sheetNumber == null) continue;
            var sheet = new Element { Id = 900 + i, CategoryId = (int)BuiltInCategory.OST_Sheets };
            Add(sheet, BuiltInParameter.SHEET_NUMBER, StorageType.String, sheetNumber);
            var viewport = new Element { Id = 950 + i, ViewportViewId = elevation.Id, SerializedOwnerDbViewId = sheet.Id };
            Add(viewport, BuiltInParameter.VIEWPORT_DETAIL_NUMBER, StorageType.String, detail!);
            views.AddRange([sheet, viewport]);
        }
        var level = new Element { Id = 500, CategoryId = (int)BuiltInCategory.OST_Levels };
        Add(level, BuiltInParameter.LEVEL_ELEV, StorageType.Double, 0.0);
        var body = new Element
        {
            Id = 700,
            BoundingBox = [-6 / FeetToMillimetres, -6 / FeetToMillimetres, 0, 6 / FeetToMillimetres, 6 / FeetToMillimetres, 0],
        };
        var pointer = new Element
        {
            Id = 701,
            BoundingBox = [-4.2 / FeetToMillimetres, 0, 0, 4.2 / FeetToMillimetres, 9.3 / FeetToMillimetres, 0],
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo { Elements = [plan, .. views, level, body, pointer] });
        document.RawData.PlanViewRanges = new Dictionary<int, (double[], int[])> { [plan.Id] = ([4.0], [level.Id]) };
        document.RawData.PlanElevationMarks = [new(800, 0, 0, body.Id, Math.PI / 4, true, arrows)];
        document.RawData.TitleBlockLabels = new Dictionary<int, IReadOnlyList<TfBlockDeserializer.TitleBlockLabel>>
        {
            [body.Id] = [Label(0.4, -0.2, BuiltInParameter.VIEWER_SHEET_NUMBER)],
            [pointer.Id] =
            [
                Label(-1.88, 10.83, BuiltInParameter.VIEWER_DETAIL_NUMBER),
                Label(0, 14, BuiltInParameter.VIEW_NAME),
            ],
        };
        return (document, plan);

        static TfBlockDeserializer.TitleBlockLabel Label(double x, double y, BuiltInParameter parameter) =>
            new(x / FeetToMillimetres, y / FeetToMillimetres, 0, 0, 1, 1, 0, 3.5 / FeetToMillimetres,
                20 / FeetToMillimetres, 1, 0x2481, (int)parameter, "", "");
    }

    private static void Add(Element element, BuiltInParameter id, StorageType storage, object value) =>
        element.Parameters.Add(BipHelpers.MakeBipParam((int)id, id.ToString(), storage, value));
}
