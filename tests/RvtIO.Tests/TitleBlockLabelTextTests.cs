using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Print;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The text of a title block label (SheetComposer.TitleBlockLabelText): the parameters it can resolve and the
/// order, prefixes, suffixes, spaces and line breaks of a label with several parameters.</summary>
public class TitleBlockLabelTextTests
{
    private const int SharedParameterId = 912345;

    private static void Add(Element element, BuiltInParameter id, StorageType storage, object value) =>
        element.Parameters.Add(BipHelpers.MakeBipParam((int)id, id.ToString(), storage, value));

    private static (RvtDocument Document, Element Sheet) Document()
    {
        var sheet = new Element { Id = 1, CategoryId = (int)BuiltInCategory.OST_Sheets };
        Add(sheet, BuiltInParameter.SHEET_NUMBER, StorageType.String, "A101");
        Add(sheet, BuiltInParameter.SHEET_NAME, StorageType.String, "Plans");
        Add(sheet, BuiltInParameter.SHEET_DESIGNED_BY, StorageType.String, "Designer");
        Add(sheet, BuiltInParameter.SHEET_APPROVED_BY, StorageType.String, "Approver");
        Add(sheet, BuiltInParameter.SHEET_ISSUE_DATE, StorageType.String, "2026-12-10");
        Add(sheet, BuiltInParameter.SHEET_CHECKED_BY, StorageType.String, "");
        // A yes/no or number parameter needs Revit's formatting and is not printed.
        Add(sheet, BuiltInParameter.SHEET_SCHEDULED, StorageType.Integer, 1);
        // Stored current revision fields still print nothing: they depend on the revision clouds on the sheet.
        Add(sheet, BuiltInParameter.SHEET_CURRENT_REVISION, StorageType.String, "B");
        Add(sheet, BuiltInParameter.SHEET_CURRENT_REVISION_DATE, StorageType.String, "2026-12-01");
        sheet.Parameters.Add(new Parameter { Id = SharedParameterId, StorageType = StorageType.String, Value = "Stage P" });

        var info = new Element { Id = 2, CategoryId = (int)BuiltInCategory.OST_ProjectInformation };
        Add(info, BuiltInParameter.PROJECT_NAME, StorageType.String, "Tower");
        Add(info, BuiltInParameter.PROJECT_NUMBER, StorageType.String, "P-01");
        Add(info, BuiltInParameter.PROJECT_ADDRESS, StorageType.String, "1 Main Street");
        Add(info, BuiltInParameter.PROJECT_STATUS, StorageType.String, "Tender");
        Add(info, BuiltInParameter.PROJECT_AUTHOR, StorageType.String, "Studio");
        Add(info, BuiltInParameter.PROJECT_BUILDING_NAME, StorageType.String, "Block B");
        Add(info, BuiltInParameter.PROJECT_ORGANIZATION_DESCRIPTION, StorageType.String, "Architects");

        var document = RvtDocument.FromInfo(new RevitFileInfo { Elements = [sheet, info] });
        return (document, sheet);
    }

    private static TfBlockDeserializer.TitleBlockLabel Label(int parameter, string prefix = "", string suffix = "") =>
        new(0, 0, 0, 0, 1, 1, 0, 0.01, 0.1, 1, 0, parameter, prefix, suffix);

    private static TfBlockDeserializer.TitleBlockLabel Label(params TfBlockDeserializer.TagLabelParameter[] parts) =>
        new(0, 0, 0, 0, 1, 1, 0, 0.01, 0.1, 1, 0, parts[0].ParamId, parts[0].Prefix, parts[0].Suffix)
            { Parameters = parts };

    private static TfBlockDeserializer.TagLabelParameter Part(BuiltInParameter parameter, string prefix = "",
        string suffix = "", int spaces = 0, bool lineBreak = false) =>
        new((int)parameter, prefix, suffix, null, spaces, lineBreak, false);

    [Theory]
    [InlineData(BuiltInParameter.SHEET_DESIGNED_BY, "Designer")]
    [InlineData(BuiltInParameter.SHEET_APPROVED_BY, "Approver")]
    [InlineData(BuiltInParameter.SHEET_ISSUE_DATE, "2026-12-10")]
    [InlineData(BuiltInParameter.PROJECT_ADDRESS, "1 Main Street")]
    [InlineData(BuiltInParameter.PROJECT_STATUS, "Tender")]
    [InlineData(BuiltInParameter.PROJECT_AUTHOR, "Studio")]
    [InlineData(BuiltInParameter.PROJECT_BUILDING_NAME, "Block B")]
    [InlineData(BuiltInParameter.PROJECT_ORGANIZATION_DESCRIPTION, "Architects")]
    [InlineData(BuiltInParameter.SHEET_NUMBER, "A101")]
    [InlineData(BuiltInParameter.PROJECT_NAME, "Tower")]
    public void SingleParameter_PrintsTheStoredSheetOrProjectText(BuiltInParameter parameter, string expected)
    {
        var (document, sheet) = Document();
        Assert.Equal("[" + expected + "]",
            SheetComposer.TitleBlockLabelText(document, sheet, "1 : 100", Label((int)parameter, "[", "]")));
    }

    [Fact]
    public void SingleParameter_PrintsASharedTextParameterOfTheSheet()
    {
        var (document, sheet) = Document();
        Assert.Equal("Stage P", SheetComposer.TitleBlockLabelText(document, sheet, "", Label(SharedParameterId)));
    }

    [Theory]
    [InlineData(BuiltInParameter.SHEET_CHECKED_BY)]
    [InlineData(BuiltInParameter.SHEET_SCHEDULED)]
    [InlineData(BuiltInParameter.SHEET_CURRENT_REVISION)]
    [InlineData(BuiltInParameter.SHEET_CURRENT_REVISION_DATE)]
    public void SingleParameter_WithoutAPrintableValue_PrintsNothingAndNoAffixes(BuiltInParameter parameter)
    {
        var (document, sheet) = Document();
        Assert.Equal("", SheetComposer.TitleBlockLabelText(document, sheet, "", Label((int)parameter, "Rev ", ".")));
    }

    [Fact]
    public void SeveralParameters_PrintInTheSavedOrderWithAffixesAndSpaces()
    {
        var (document, sheet) = Document();
        var label = Label(Part(BuiltInParameter.PROJECT_NUMBER, "No. "),
            Part(BuiltInParameter.SHEET_NUMBER, "", ",", spaces: 1),
            Part(BuiltInParameter.SHEET_NAME, "(", ")", spaces: 2));
        Assert.Equal("No. P-01 A101,  (Plans)", SheetComposer.TitleBlockLabelText(document, sheet, "", label));
    }

    [Fact]
    public void SeveralParameters_SavedLineBreakStartsANewLine()
    {
        var (document, sheet) = Document();
        var label = Label(Part(BuiltInParameter.PROJECT_NAME),
            Part(BuiltInParameter.PROJECT_ADDRESS, lineBreak: true));
        Assert.Equal("Tower\n1 Main Street", SheetComposer.TitleBlockLabelText(document, sheet, "", label));
    }

    [Fact]
    public void SeveralParameters_BlankParameterIsLeftOutWithItsAffixesAndTheBreakAfterIt()
    {
        var (document, sheet) = Document();
        var label = Label(Part(BuiltInParameter.PROJECT_NAME),
            Part(BuiltInParameter.SHEET_CHECKED_BY, "Checked: ", ";", spaces: 1, lineBreak: true),
            Part(BuiltInParameter.SHEET_DESIGNED_BY, "by ", spaces: 1, lineBreak: true));
        Assert.Equal("Tower by Designer", SheetComposer.TitleBlockLabelText(document, sheet, "", label));
    }

    [Fact]
    public void SeveralParameters_AllBlank_PrintNothing()
    {
        var (document, sheet) = Document();
        var label = Label(Part(BuiltInParameter.SHEET_CHECKED_BY, "A"), Part(BuiltInParameter.SHEET_CURRENT_REVISION, "B"));
        Assert.Equal("", SheetComposer.TitleBlockLabelText(document, sheet, "", label));
    }
}
