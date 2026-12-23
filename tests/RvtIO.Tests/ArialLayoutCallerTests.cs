using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Pdf;
using RvtIO.Print;
using Xunit;

namespace RvtIO.Tests;

/// <summary>Texts saved in regular Arial take the Arial layout only when the font they are drawn with has the metrics of
/// Arial. A font of another kind, which RVTIO_FONTS can name, is laid out by its own advances.</summary>
public class ArialLayoutCallerTests
{
    private const double Feet = 304.8;

    public static TheoryData<string> Callers => new("title block text", "section note", "drafting note",
        "structural tag", "keynote", "sheet note");

    [Theory]
    [MemberData(nameof(Callers))]
    public void RegularArial_TakesTheArialLayoutUnderTheBundledFont(string caller)
    {
        var font = PdfFonts.LoadBundled("LiberationSans-Regular");

        Assert.NotEqual(Draw(caller, font, regularArial: false), Draw(caller, font, regularArial: true));
    }

    [Theory]
    [MemberData(nameof(Callers))]
    public void RegularArial_KeepsTheOwnLayoutOfAnotherFont(string caller)
    {
        var font = new PdfTrueTypeFont(PdfFonts.LoadBundled("LiberationSans-Regular").File_, "DejaVuSans");

        Assert.Equal(Draw(caller, font, regularArial: false), Draw(caller, font, regularArial: true));
    }

    [Theory]
    [MemberData(nameof(Callers))]
    public void RegularArial_MeasuresTheFontItIsDrawnWith(string caller)
    {
        // RVTIO_FONTS can name any font arial.ttf, so the name says nothing about its advances.
        var font = new PdfTrueTypeFont(PdfFonts.LoadBundled("LiberationMono-Regular").File_, "arial");

        double[] own = Lefts(Draw(caller, font, regularArial: false));
        double[] arial = Lefts(Draw(caller, font, regularArial: true));

        // The layout of Arial rounds each of the nine advances to a whole pixel and insets a centred line by half.
        Assert.Equal(own.Length, arial.Length);
        Assert.All(own.Zip(arial), pair => Assert.InRange(pair.Second - pair.First, -1.5, 1.5));

        static double[] Lefts(string content) => System.Text.RegularExpressions.Regex
            .Matches(content, @"(-?[\d.]+) -?[\d.]+ T[dm] ")
            .Select(match => double.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture))
            .ToArray();
    }

    private static string Draw(string caller, PdfTrueTypeFont font, bool regularArial)
    {
        const int viewId = 10, symbolId = 30, styleId = 31;
        const string text = "WWWW WWWW";
        var page = new PdfDocument { Font = font }.AddPage(PdfPageSize.A3);
        var crop = new ViewCropFrame(0, 0, 0, [1, 0, 0], [0, 0, 1], [0, 1, 0], 0, 0, 100, 100, true);
        var view = new Element { Id = viewId, ViewCrop = crop };
        var note = new RevitFileInfo.PlanNote(text, 9, 0.2, 0.2, 0.3, 0.02, false, false, true, 0, 71,
            false, [], 0, 0, 100) { RegularArial = regularArial };
        var info = new RevitFileInfo { Elements = [view] };
        switch (caller)
        {
            case "title block text":
                SheetComposer.DrawTitleBlockText(page, [text], 100, 100, 9 * 25.4 / 72, 5, 0x480, 1, 0, 0, 1,
                    useArialLayout: regularArial, allowOtherArialSizes: true);
                break;
            case "section note":
                info.PlanNotes = new Dictionary<int, List<RevitFileInfo.PlanNote>>
                {
                    [viewId] = [note with { SpatialLayout = new([0.2, 0, 0.2], [1, 0, 0], [0, 0, 1], true, regularArial) }],
                };
                view.NativeRootClassName = "DBViewSection";
                view.ViewHorizontalDirection = [1, 0, 0];
                view.ViewVerticalDirection = [0, 0, 1];
                PlanPrinter.DrawSectionNotes(page, RvtDocument.FromInfo(info), view, 1, 0, 0, 0, 0);
                break;
            case "drafting note":
                Assert.True(PlanPrinter.DrawTextNote(page, RvtDocument.FromInfo(info),
                    note with { DraftingAnchor = new(false, true, regularArial, 1) }, x => x * Feet, y => y * Feet));
                break;
            case "sheet note":
                Assert.True(PlanPrinter.DrawTextNote(page, RvtDocument.FromInfo(info), note,
                    x => x * Feet, y => y * Feet, useSheetFontMetrics: true));
                break;
            case "structural tag":
                var type = new Element { Id = 21 };
                type.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.ALL_MODEL_TYPE_NAME, "Type",
                    StorageType.String, text));
                info.Elements = [view, type, new Element
                    { Id = 20, TypeId = type.Id, CategoryId = (int)BuiltInCategory.OST_StructuralFraming }];
                info.StructuralSectionTags = new Dictionary<int, List<RevitFileInfo.StructuralSectionTag>>
                {
                    [viewId] = [new(40, 20, symbolId, (int)BuiltInCategory.OST_StructuralFramingTags, [50, 0, 50],
                        false, null, null, null)],
                };
                info.StructuralSectionTagStyles = new Dictionary<int, RevitFileInfo.StructuralSectionTagStyle>
                {
                    [symbolId] = new(Label((int)BuiltInParameter.ALL_MODEL_TYPE_NAME), 9, regularArial, 0, 0, 0),
                };
                ElevationPrinter.DrawStructuralSectionTags(page, RvtDocument.FromInfo(info), view, crop, Feet, 0, 0, 0, 0);
                break;
            case "keynote":
                info.SectionKeynotes = new Dictionary<int, List<RevitFileInfo.SectionKeynote>>
                    { [viewId] = [new(20, symbolId, text, "Masonry", [50, 0, 50], [20, 0, 50], [10, 0, 45])] };
                info.SectionKeynoteStyles = new Dictionary<int, RevitFileInfo.SectionKeynoteStyle>
                    { [symbolId] = new(Label((int)BuiltInParameter.KEYNOTE_NUMBER), 9, [-.02, -.008, 0, .02, .008, 0]) };
                info.OpaqueSymbolLabelStyles = new HashSet<int> { styleId };
                info.RegularArialSymbolLabelStyles = regularArial ? new HashSet<int> { styleId } : null;
                DetailAnnotations.DrawSectionKeynotes(page, RvtDocument.FromInfo(info), view, crop, Feet, 0, 0, 0, 0);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(caller), caller, null);
        }
        Assert.Contains(" Tj", page.Content);
        return page.Content;

        static TfBlockDeserializer.TitleBlockLabel Label(int parameter) =>
            new(0, 0, 0, 0, 1, 1, 0, 0.013, 0.036, styleId, 0x480, parameter, "", "");
    }
}
