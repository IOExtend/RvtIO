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

    private static (RvtDocument Document, Element Plan) Marked(int planDiscipline, int elevationDiscipline)
    {
        var plan = new Element { Id = 400, CategoryId = (int)BuiltInCategory.OST_Views };
        Add(plan, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, planDiscipline);
        plan.ViewCrop = new(0, 0, 0, [1, 0, 0], [0, 1, 0], [0, 0, -1], -100, -100, 100, 100, false);
        var elevation = new Element { Id = 600, CategoryId = (int)BuiltInCategory.OST_Views, ViewDirection = [0, 1, 0] };
        Add(elevation, BuiltInParameter.VIEW_DISCIPLINE, StorageType.Integer, elevationDiscipline);
        elevation.ViewCrop = new(0, 0, 0, [1, 0, 0], [0, 0, 1], [0, 1, 0], -10, -10, 10, 10, false);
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
        var document = RvtDocument.FromInfo(new RevitFileInfo { Elements = [plan, elevation, level, body, pointer] });
        document.RawData.PlanViewRanges = new Dictionary<int, (double[], int[])> { [plan.Id] = ([4.0], [level.Id]) };
        document.RawData.PlanElevationMarks = [new(800, 0, 0, body.Id, Math.PI / 4, true, 801, elevation.Id, pointer.Id, 0)];
        return (document, plan);
    }

    private static void Add(Element element, BuiltInParameter id, StorageType storage, object value) =>
        element.Parameters.Add(BipHelpers.MakeBipParam((int)id, id.ToString(), storage, value));
}
