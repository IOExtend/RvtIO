using System.Globalization;
using System.Text.RegularExpressions;
using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Pdf;
using RvtIO.Print;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The filled section mark where a vertical view shows another section (ElevationPrinter) and where a plan
/// shows a section that runs straight across it (PlanPrinter).</summary>
public class SectionViewMarkTests
{
    private const int PlanId = 29, ViewId = 30, SectionId = 31, TypeId = 32, TagId = 33, HeadId = 34, TailId = 35;
    private const double Feet = 304.8;
    private const double Scale = 50;
    private const double OriginX = 100, OriginY = 200;

    // The view looks along +y with its up axis vertical; its crop is 20 ft wide and 20 ft high above the origin.
    private static ViewCropFrame ViewCrop() =>
        new(0, 0, 0, [1, 0, 0], [0, 0, 1], [0, 1, 0], -10, 0, 10, 20, true) { FarClip = 50 };

    [SkippableTheory]
    [InlineData(1)]
    [InlineData(-1)]
    public void DrawSectionViewMarks_StandsTheMarkOneInchOfPaperPastTheCropAndLooksTheWayTheSectionLooks(int side)
    {
        // The section crosses the view 5 ft to the right of its origin and covers more heights than the view does.
        var (document, view) = Build([side, 0, 0], [[5, -5, 0], [5, 30, 0]], -30, 40);
        var page = NewPage();

        ElevationPrinter.DrawSectionViewMarks(page, document, view, view.ViewCrop!, Scale, OriginX, OriginY, 0, 0);

        double x = OriginX + 5 * Feet / Scale;
        double top = OriginY + (20 * Feet + 25.4 * Scale) / Scale, bottom = OriginY - 25.4;
        Assert.Contains(Segments(page), s => Near(s, x, top, x, bottom));
        // The tail stands 9 mm to the side the section looks to, and the sheet number says the view is not placed.
        Assert.Contains(Number(x + side * 9.144), page.Content);
        Assert.DoesNotContain(Number(x - side * 9.144), page.Content);
        Assert.True(HasText(page, "---"));
    }

    [SkippableFact]
    public void DrawSectionViewMarks_NarrowsTheMarkToTheHeightsOfTheOtherSection()
    {
        var (document, view) = Build([1, 0, 0], [[5, -5, 0], [5, 30, 0]], 2, 12);
        var page = NewPage();

        ElevationPrinter.DrawSectionViewMarks(page, document, view, view.ViewCrop!, Scale, OriginX, OriginY, 0, 0);

        double x = OriginX + 5 * Feet / Scale;
        Assert.Contains(Segments(page), s => Near(s, x, OriginY + 12 * Feet / Scale, x, OriginY + 2 * Feet / Scale));
    }

    // The view runs from 0 to 20 ft; one inch of paper is 4 1/6 ft of the model at 1:50. An end the view moved is
    // saved as feet down from the saved cut, which stands at height 0 here; zero leaves the end where it was.
    [SkippableTheory]
    [InlineData(-2, 12, 0, 0, 12, -4.166666666666667)]
    [InlineData(2, 22, 0, 0, 24.166666666666668, 2)]
    [InlineData(-30, 40, 0, -3, 24.166666666666668, 3)]
    [InlineData(-30, 40, -15, 0, 15, -4.166666666666667)]
    public void DrawSectionViewMarks_EndsPastTheEdgeItCrossesUnlessTheViewMovedTheEnd(
        double sectionBottom, double sectionTop, double head, double tail, double top, double bottom)
    {
        var (document, view) = Build([1, 0, 0], [[5, -5, 0], [5, 30, 0]], sectionBottom, sectionTop);
        document.RawData.SectionViewEnds = new Dictionary<int, IReadOnlyDictionary<int, (double Head, double Tail)>>
        {
            [ViewId] = new Dictionary<int, (double Head, double Tail)> { [800] = (head, tail) },
        };
        var page = NewPage();

        ElevationPrinter.DrawSectionViewMarks(page, document, view, view.ViewCrop!, Scale, OriginX, OriginY, 0, 0);

        double x = OriginX + 5 * Feet / Scale;
        Assert.Contains(Segments(page),
            s => Near(s, x, OriginY + top * Feet / Scale, x, OriginY + bottom * Feet / Scale));
    }

    [SkippableFact]
    public void DrawSectionViewMarks_StandsAMarkOffSquareWhereItMeetsThePlaneOfTheView()
    {
        var (document, view) = Build([1, 0, 0], [[5, -5, 0], [5.035, 30, 0]], 2, 12);
        var page = NewPage();

        ElevationPrinter.DrawSectionViewMarks(page, document, view, view.ViewCrop!, Scale, OriginX, OriginY, 0, 0);

        double x = OriginX + 5.005 * Feet / Scale;
        Assert.Contains(Segments(page), s => Near(s, x, OriginY + 12 * Feet / Scale, x, OriginY + 2 * Feet / Scale));
    }

    [SkippableTheory]
    [InlineData("inside", true)]
    [InlineData("beside the crop", false)]
    [InlineData("beside the cut line", false)]
    [InlineData("behind the view", false)]
    [InlineData("in front of the view", false)]
    [InlineData("above the view", false)]
    [InlineData("below the view", false)]
    [InlineData("not square to the view", false)]
    [InlineData("jogged", false)]
    [InlineData("hidden in coarser views", false)]
    [InlineData("a hair off square", true)]
    [InlineData("further off square", false)]
    [InlineData("wider than its saved cut", true)]
    [InlineData("without a saved view direction", true)]
    [InlineData("a callout of another section", false)]
    [InlineData("saved cut and crop on opposite sides of the view", false)]
    [InlineData("sections turned off in the view", false)]
    public void DrawSectionViewMarks_MarksOnlyTheStraightSectionsThatMeetTheCutLineOfTheView(string where, bool drawn)
    {
        double[]? direction = [1, 0, 0];
        double[][] cut = [[5, -5, 0], [5, 30, 0]];
        double bottom = -30, top = 40, coarser = 0;
        double[]? width = null;
        int parent = -1;
        switch (where)
        {
            case "beside the crop": cut = [[15, -5, 0], [15, 30, 0]]; break;
            case "beside the cut line": cut = [[8, -5, 0], [8, 30, 0]]; break;
            case "behind the view": cut = [[5, -30, 0], [5, -5, 0]]; break;
            case "in front of the view": cut = [[5, 5, 0], [5, 30, 0]]; break;
            case "above the view": bottom = 22; top = 40; break;
            case "below the view": bottom = -30; top = -2; break;
            case "not square to the view": direction = [0, 1, 0]; break;
            case "jogged": cut = [[5, -5, 0], [5, 10, 0], [6, 10, 0], [6, 30, 0]]; break;
            case "hidden in coarser views": coarser = 1 / 20.0; break;
            // 0.08 and 0.3 degrees from square.
            case "a hair off square": cut = [[5, -5, 0], [5.05, 30, 0]]; break;
            case "further off square": cut = [[5, -5, 0], [5.19, 30, 0]]; break;
            case "wider than its saved cut": cut = [[5, 5, 0], [5, 30, 0]]; width = [-5, 30]; break;
            case "without a saved view direction": direction = null; break;
            case "a callout of another section": parent = ViewId; break;
            case "saved cut and crop on opposite sides of the view": cut = [[5, 5, 0], [5, 30, 0]]; width = [-30, -5]; break;
        }
        var (document, view) = Build(direction, cut, bottom, top, coarser, width, parent);
        if (where == "sections turned off in the view")
            document.RawData.ViewHiddenCategories = new Dictionary<int, HashSet<int>>
                { [ViewId] = [(int)BuiltInCategory.OST_Sections] };
        var page = NewPage();

        ElevationPrinter.DrawSectionViewMarks(page, document, view, view.ViewCrop!, Scale, OriginX, OriginY, 0, 0);

        Assert.Equal(drawn, HasText(page, "---"));
    }

    [SkippableFact]
    public void DrawContent_DrawsAVerticalMarkOfOneLegWithAnUprightLabelAndADiameter()
    {
        // A plan section that runs along the vertical of the sheet with a head at its top end: the labels stand
        // upright and a horizontal diameter crosses the head, as for a mark of several legs.
        var (document, _) = Build([1, 0, 0], [[5, -5, 0], [5, 30, 0]], -30, 40);
        var content = new PlanPrinter.PlanContent([], [], [], [], [], [], [], [], [], [], [], 0, 0, 10000, 10000);
        var page = NewPage();
        var mark = new SectionMark([(3000, 9000), (3000, 1000)], true, "Section", SectionId);

        PlanPrinter.DrawContent(page, content, 100, 20, 20, sectionMarks: [mark], document: document, planViewId: PlanId);

        double radius = 0.02 * Feet, centerY = 20 + 9000.0 / 100 + radius;
        Assert.Contains(Segments(page), s => Near(s, 50 - radius, centerY, 50 + radius, centerY));
        Assert.True(HasText(page, "---"));
        Assert.DoesNotContain(" Tm ", page.Content);
    }

    [SkippableFact]
    public void DrawSectionViewMarks_InksTheLineWithTheAnnotationPenNotThePenOfTheViewScale()
    {
        var (document, view) = Build([1, 0, 0], [[5, -5, 0], [5, 30, 0]], -30, 40);
        var page = NewPage();

        ElevationPrinter.DrawSectionViewMarks(page, document, view, view.ViewCrop!, Scale, OriginX, OriginY, 0, 0);

        // The model pen of the Sections category is 0.18 mm at 1:50, its draft pen 0.1 mm at every scale.
        Assert.Contains($"{Number(0.1)} w", page.Content);
        Assert.DoesNotContain($"{Number(0.18)} w", page.Content);
    }

    [SkippableTheory]
    [InlineData(-30, true, true, 15)]
    // A plan whose crop is off shows the whole width of the section, wherever its crop box stands.
    [InlineData(-30, false, true, 15)]
    [InlineData(20, false, true, 15)]
    // A trace that stands outside the crop of the plan is not drawn there at all, so it is not stretched either.
    [InlineData(20, true, false, 6)]
    // The plan the section was drawn in keeps its saved trace; any other view the section was drawn in does not matter.
    [InlineData(-30, false, false, 6, 200)]
    [InlineData(-30, false, true, 15, 201)]
    public void SectionMarks_StretchesAStraightSectionToItsCropWidthWhereThePlanShowsIt(
        double planLeftFeet, bool cropped, bool stretched, double headFeet, int drawnIn = 0)
    {
        const int plan = 200, viewer = 300;
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements =
            {
                new Element
                {
                    Id = plan, ViewAnnotationCropActive = true,
                    ViewCrop = new(0, 0, 0, [1, 0, 0], [0, 1, 0], [0, 0, 1], planLeftFeet, -30, planLeftFeet + 60, 30, cropped),
                },
                new Element
                {
                    Id = 100, CategoryId = (int)BuiltInCategory.OST_Views, NativeRootClassName = "DBViewSection",
                    Name = "Section", ViewOrigin = [10, 0, 6], ViewDirection = [-1, 0, 0],
                    ViewVerticalDirection = [0, 0, 1], ViewHorizontalDirection = [0, 1, 0], SectionViewerId = viewer,
                    // The crop runs 6 ft below the origin and 15 ft above it along the trace; the saved cut only 6 ft either way.
                    ViewCrop = new(10, 0, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -6, 0, 15, 10, true),
                },
            },
            SectionViews = new Dictionary<int, (int, double, IReadOnlyList<double[]>?)>
            {
                [viewer] = (-1, 0.01, [[10, 6, 0], [10, -6, 0]]),
            },
            SectionCreationViews = drawnIn == 0 ? null : new Dictionary<int, int> { [viewer] = drawnIn },
        });

        var mark = Assert.Single(ElevationPrinter.SectionMarks(document, plan, 100));

        Assert.Equal(stretched, mark.UsesPlanExtent);
        // The head stays at the end it was at.
        Assert.Equal(2, mark.Points.Count);
        double[] expectedY = [headFeet * Feet, -6 * Feet];
        for (int i = 0; i < 2; i++)
        {
            Assert.Equal(10 * Feet, mark.Points[i].X, 6);
            Assert.Equal(expectedY[i], mark.Points[i].Y, 6);
        }
    }

    // The saved cut can stand wholly outside a cropped plan while the section is wide enough to cross it. The plan then
    // draws the section, cut to its annotation crop where it has one.
    [Theory]
    [InlineData(true, 38.333333333333336, -38.333333333333336)]
    [InlineData(false, 106, -90)]
    public void SectionMarks_CutsAWideSectionToTheAnnotationCropOfThePlan(
        bool annotationCrop, double headFeet, double tailFeet)
    {
        const int plan = 200, viewer = 300;
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements =
            {
                new Element
                {
                    Id = plan, ViewAnnotationCropActive = annotationCrop,
                    // One inch on paper, 8 1/3 ft at 1:100.
                    ViewAnnotationCrop = (1.0 / 12, 1.0 / 12, 1.0 / 12, 1.0 / 12),
                    ViewCrop = new(0, 0, 0, [1, 0, 0], [0, 1, 0], [0, 0, 1], -30, -30, 30, 30, true),
                },
                new Element
                {
                    Id = 100, CategoryId = (int)BuiltInCategory.OST_Views, NativeRootClassName = "DBViewSection",
                    Name = "Section", ViewOrigin = [10, 100, 6], ViewDirection = [-1, 0, 0],
                    ViewVerticalDirection = [0, 0, 1], ViewHorizontalDirection = [0, 1, 0], SectionViewerId = viewer,
                    ViewCrop = new(10, 100, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -190, 0, 6, 10, true),
                },
            },
            SectionViews = new Dictionary<int, (int, double, IReadOnlyList<double[]>?)>
            {
                [viewer] = (-1, 0.01, [[10, 106, 0], [10, 94, 0]]),
            },
        });

        var mark = Assert.Single(ElevationPrinter.SectionMarks(document, plan, 100));

        Assert.True(mark.UsesPlanExtent);
        double[] expectedY = [headFeet * Feet, tailFeet * Feet];
        for (int i = 0; i < 2; i++)
        {
            Assert.Equal(10 * Feet, mark.Points[i].X, 6);
            Assert.Equal(expectedY[i], mark.Points[i].Y, 6);
        }
    }

    // Two sections in one plane share one mark: the one that reaches the plan, not the one whose cut stands outside it.
    [Theory]
    [InlineData(100)]
    [InlineData(101)]
    public void SectionMarks_KeepsTheSectionThatReachesThePlanOfTwoInOnePlane(int wide)
    {
        const int plan = 200;
        Element Section(int id) => new()
        {
            Id = id, CategoryId = (int)BuiltInCategory.OST_Views, NativeRootClassName = "DBViewSection",
            Name = "Section", ViewOrigin = [10, 100, 6], ViewDirection = [-1, 0, 0],
            ViewVerticalDirection = [0, 0, 1], ViewHorizontalDirection = [0, 1, 0], SectionViewerId = id + 200,
            ViewCrop = new(10, 100, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], id == wide ? -190 : -6, 0, 6, 10, true),
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements =
            {
                new Element { Id = plan, ViewCrop = new(0, 0, 0, [1, 0, 0], [0, 1, 0], [0, 0, 1], -30, -30, 30, 30, true) },
                Section(100),
                Section(101),
            },
            SectionViews = new Dictionary<int, (int, double, IReadOnlyList<double[]>?)>
            {
                [300] = (-1, 0.01, [[10, 106, 0], [10, 94, 0]]),
                [301] = (-1, 0.01, [[10, 106, 0], [10, 94, 0]]),
            },
        });

        var mark = Assert.Single(ElevationPrinter.SectionMarks(document, plan, 100));

        Assert.Equal(wide, mark.ViewId);
        Assert.True(mark.UsesPlanExtent);
    }

    // A jogged section whose first leg crosses the plan keeps its mark, though the line between its ends misses it.
    [Fact]
    public void SectionMarks_KeepsAJoggedMarkWhoseLegCrossesThePlan()
    {
        const int plan = 200;
        Element Section(int id) => new()
        {
            Id = id, CategoryId = (int)BuiltInCategory.OST_Views, NativeRootClassName = "DBViewSection",
            Name = "Section", ViewOrigin = [10, 100, 6], ViewDirection = [-1, 0, 0],
            ViewVerticalDirection = [0, 0, 1], ViewHorizontalDirection = [0, 1, 0], SectionViewerId = id + 200,
            ViewCrop = new(10, 100, 0, [0, 1, 0], [0, 0, 1], [-1, 0, 0], -106, 0, 6, 10, true),
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements =
            {
                new Element { Id = plan, ViewCrop = new(0, 0, 0, [1, 0, 0], [0, 1, 0], [0, 0, 1], -30, -30, 10.5, 30, true) },
                Section(100),
                Section(101),
            },
            SectionViews = new Dictionary<int, (int, double, IReadOnlyList<double[]>?)>
            {
                [300] = (-1, 0.01, [[10, 106, 0], [10, 20, 0], [12, 20, 0], [12, -80, 0]]),
                [301] = (-1, 0.01, [[10, 106, 0], [10, 0, 0]]),
            },
        });

        var mark = Assert.Single(ElevationPrinter.SectionMarks(document, plan, 100));

        Assert.Equal(100, mark.ViewId);
    }

    private static (RvtDocument Document, Element View) Build(double[]? direction, double[][] cut,
        double sectionBottom, double sectionTop, double coarser = 0, double[]? width = null, int parent = -1)
    {
        // The section runs along y: its crop is as wide as its cut unless told otherwise.
        width ??= [cut.Min(point => point[1]), cut.Max(point => point[1])];
        double tip = 0.02 * Math.Sqrt(2);
        // The view is cut along 12 ft of its width, 6 ft to either side of its origin.
        var view = new Element
        {
            Id = ViewId, CategoryId = (int)BuiltInCategory.OST_Views, NativeRootClassName = "DBViewSection",
            SectionViewerId = 801, ViewCrop = ViewCrop(),
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements =
            {
                new Element { Id = PlanId, ViewCrop = new(0, 0, 0, [1, 0, 0], [0, 1, 0], [0, 0, 1], -20, -20, 20, 20, true) },
                view,
                new Element
                {
                    Id = SectionId, TypeId = TypeId, CategoryId = (int)BuiltInCategory.OST_Views,
                    NativeRootClassName = "DBViewSection", SectionViewerId = 800, ViewDirection = direction,
                    ViewCrop = new(5, 10, 0, [0, -1, 0], [0, 0, 1], [1, 0, 0], 10 - width[1], sectionBottom, 10 - width[0],
                        sectionTop, true),
                },
                new Element { Id = TypeId, Parameters = { Param(BuiltInParameter.SECTION_TAG, TagId) } },
                new Element { Id = HeadId, FamilyName = "M_Section Head - Filled",
                    BoundingBox = [-0.02 - tip, -0.02, 0, -0.02 + tip, tip, 0] },
                new Element { Id = TailId, FamilyName = "M_Section Tail - Filled", BoundingBox = [-0.007, 0, 0, 0, 0.03, 0] },
            },
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
                { [900] = ((int)BuiltInCategory.OST_Sections, -1, 1, 1, 0, 0) },
            PenWidthTable = (new Dictionary<int, double[]> { [50] = [0.18 / Feet] }, [0.1 / Feet]),
            SectionMarkerSymbols = new Dictionary<int, (int Head, int Tail)> { [TagId] = (HeadId, TailId) },
            TitleBlockLabels = new Dictionary<int, IReadOnlyList<TfBlockDeserializer.TitleBlockLabel>>
            {
                [HeadId] =
                [
                    new(-0.02, 0.009, 0, 0, 1, 1, 0, 0.01, 0.08, 1, 0x480,
                        (int)BuiltInParameter.VIEWER_DETAIL_NUMBER, "", ""),
                    new(-0.02, -0.009, 0, 0, 1, 1, 0, 0.01, 0.08, 1, 0x480,
                        (int)BuiltInParameter.VIEWER_SHEET_NUMBER, "", ""),
                ],
            },
        });
        document.RawData.SectionViews = new Dictionary<int, (int, double, IReadOnlyList<double[]>?)>
        {
            [800] = (parent, coarser, cut),
            [801] = (-1, 0, [[-6, 0, 0], [6, 0, 0]]),
        };
        return (document, view);
    }

    private static PdfPage NewPage()
    {
        var font = PdfFonts.TryFind(out _) ?? throw new SkipException("No TrueType font was found on this machine.");
        return new PdfDocument { Font = font }.AddPage(PdfPageSize.A3);
    }

    private static bool HasText(PdfPage page, string value) => page.Content.Contains(
        $"<{string.Concat(value.Select(character => page.Owner.Font!.GlyphOf(character).ToString("X4")))}> Tj",
        StringComparison.Ordinal);

    private static string Number(double millimetres) =>
        Math.Round(millimetres * 72 / 25.4, 4).ToString("0.####", CultureInfo.InvariantCulture);

    private static List<(double X1, double Y1, double X2, double Y2)> Segments(PdfPage page)
    {
        const string number = @"(-?[\d.]+)";
        return Regex.Matches(page.Content, $@"(?m)^{number} {number} m {number} {number} l S$")
            .Select(match => (X1: Millimetres(match, 1), Y1: Millimetres(match, 2),
                X2: Millimetres(match, 3), Y2: Millimetres(match, 4))).ToList();

        static double Millimetres(Match match, int group) =>
            double.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture) * 25.4 / 72;
    }

    private static bool Near((double X1, double Y1, double X2, double Y2) segment, double x1, double y1, double x2, double y2) =>
        Math.Abs(segment.X1 - x1) < 0.01 && Math.Abs(segment.Y1 - y1) < 0.01
        && Math.Abs(segment.X2 - x2) < 0.01 && Math.Abs(segment.Y2 - y2) < 0.01;

    private static Parameter Param(BuiltInParameter id, object value) =>
        new() { Id = (int)id, Definition = new() { Id = (int)id }, StorageType = StorageType.ElementId, Value = value };
}
