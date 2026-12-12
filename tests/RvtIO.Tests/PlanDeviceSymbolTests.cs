using System.Globalization;
using System.Text.RegularExpressions;
using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Pdf;
using RvtIO.Print;
using Xunit;

namespace RvtIO.Tests;

public class PlanDeviceSymbolTests
{
    private const int ViewId = 10, LevelId = 20, DeviceId = 30;
    private const double PointsPerMillimetre = 72 / 25.4;

    [Theory]
    [InlineData(0, 1, 100)]
    [InlineData(-1, 0, 100)]
    [InlineData(0, -1, 100)]
    [InlineData(1, 0, 50)]
    public void SymbolTopPointsAwayFromTheFaceAndKeepsItsPaperSize(double normalX, double normalY, int scale)
    {
        // The anchor lies one model foot along the family's x axis, which this device turns to the model's y axis.
        var symbol = new PretaggedSymbol([1, 0, 0],
            [new([[0, 0, 0], [0, 0.01, 0]], 0), new([[0, 0, 0], [0.01, 0, 0]], 0)], [], null);

        var lines = Lines(Draw(Document([normalX, normalY, 0], symbol), scale));

        double x = (10 * 304.8 / scale + 5) * PointsPerMillimetre, y = (21 * 304.8 / scale + 5) * PointsPerMillimetre;
        double length = 3.048 * PointsPerMillimetre;
        Assert.Equal(2, lines.Count);
        // The first stroke goes to the top of the symbol, the second to its right.
        foreach (var (line, endX, endY) in new[] { (lines[0], normalX, normalY), (lines[1], normalY, -normalX) })
        {
            Assert.Equal(x, line.X1, 3);
            Assert.Equal(y, line.Y1, 3);
            Assert.Equal(x + endX * length, line.X2, 3);
            Assert.Equal(y + endY * length, line.Y2, 3);
        }
    }

    [Theory]
    [InlineData("none", true)]
    [InlineData("fine detail", false)]
    [InlineData("ceiling plan", false)]
    [InlineData("hidden element", false)]
    [InlineData("hidden category", false)]
    [InlineData("other level", false)]
    public void SymbolFollowsItsDetailConditionAndTheVisibilityOfTheDevice(string reason, bool drawn)
    {
        // The stored condition reads "detail level is not fine".
        var symbol = new PretaggedSymbol([0, 0, 0], [new([[0, 0, 0], [0, 0.01, 0]], 0)], [], (0, 3));
        var document = Document([0, 1, 0], symbol, detail: reason == "fine detail" ? 3 : 2,
            level: reason == "other level" ? LevelId + 1 : LevelId);
        if (reason == "ceiling plan")
            document.GetElement(ViewId)!.NativeListFields =
                new(new Dictionary<string, int> { [TfClassNames.Key("DBViewPlan", "m_planViewType")] = 2 });
        if (reason == "hidden element")
            document.RawData.ViewHiddenElements = new Dictionary<int, HashSet<int>> { [ViewId] = [DeviceId] };
        if (reason == "hidden category")
            document.RawData.ViewHiddenCategories = new Dictionary<int, HashSet<int>>
                { [ViewId] = [(int)BuiltInCategory.OST_LightingDevices] };

        Assert.Equal(drawn ? 1 : 0, Lines(Draw(document, 100)).Count);
    }

    [SkippableFact]
    public void LabelHangsFromItsStoredCornerAndTurnsWithTheSymbol()
    {
        var symbol = new PretaggedSymbol([0, 0, 0], [], [new("OS", 0, 0.01, 1, 0, 9)], null);

        var font = PdfFonts.TryFind(out _) ?? throw new SkipException("No TrueType font was found on this machine.");
        var page = new PdfDocument { Font = font }.AddPage(new(500, 500));
        PlanPrinter.DrawDeviceSymbols(page, Document([-1, 0, 0], symbol), ViewId, LevelId, EmptyContent(), 100, 5, 5);

        var text = Regex.Match(page.Content, @"BT /F\d+ 9 Tf (\S+) (\S+) (\S+) (\S+) (\S+) (\S+) Tm ");
        Assert.True(text.Success);
        double Value(int group) => double.Parse(text.Groups[group].Value, CultureInfo.InvariantCulture);
        // The face looks west, so the text reads upwards and its top lies to the left of the baseline.
        Assert.Equal(0, Value(1), 6);
        Assert.Equal(1, Value(2), 6);
        double cornerX = (10 * 3.048 + 5 - 3.048) * PointsPerMillimetre;
        // The baseline lies one ascent under the corner: more than half the type size and less than all of it.
        Assert.InRange(Value(5) - cornerX, 0.5 * 9, 9);
        Assert.Equal((20 * 3.048 + 5) * PointsPerMillimetre, Value(6), 3);
    }

    [SkippableFact]
    public void Read_ElectricalDevicesRetainTheAnnotationOfTheirType()
    {
        const string file = "rme_advanced_sample_project.rvt";
        string path = TestFiles.TryFindRelative(Path.Combine("2022", file)) ?? TestFiles.Find(file);
        var document = RvtDocument.Open(path);

        var devices = document.Elements.Where(element => element.DeviceSymbol != null).ToList();
        var sensors = devices.Where(element => element.TypeId == 437898).ToList();

        Assert.Equal(54, sensors.Count);
        var symbol = Assert.Single(sensors[0].DeviceSymbol!.Symbols);
        Assert.Equal(3, symbol.Curves.Count);
        Assert.Equal((0, 3), symbol.Detail);
        // The anchor is a point of the family, below its origin on the wall.
        Assert.Equal(-0.2275, symbol.Anchor[1], 3);
        var label = Assert.Single(symbol.Labels);
        Assert.Equal("OS", label.Text);
        Assert.Equal(9.5, label.FontPoints, 6);
        // Receptacles have strokes only.
        Assert.All(devices.Where(element => element.TypeId == 342654),
            element => Assert.Empty(Assert.Single(element.DeviceSymbol!.Symbols).Labels));
        // Air terminals keep annotations in their types too; they are not electrical devices.
        Assert.DoesNotContain(devices, element => element.CategoryId == (int)BuiltInCategory.OST_DuctTerminal);

        // A wire from one of the sensors keeps the point on the symbol it starts from, in paper feet.
        var wire = document.GetElement(475725)!;
        Assert.Contains(wire.SerializedConnectorGraph!.Single(connector => connector.Index == 0).Refs,
            other => other.Id == 438697);
        Assert.Contains(sensors, sensor => sensor.Id == 438697);
        Assert.Equal(0.00197, wire.PlanWire!.StartOffset!.Value.X, 5);
        Assert.Equal(0.00824, wire.PlanWire.StartOffset.Value.Z, 5);
    }

    private static RvtDocument Document(double[] normal, PretaggedSymbol symbol, int detail = 2, int level = LevelId)
    {
        var view = new Element { Id = ViewId };
        view.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.VIEW_DETAIL_LEVEL, "Detail",
            StorageType.Integer, detail));
        var device = new Element
        {
            Id = DeviceId, CategoryId = (int)BuiltInCategory.OST_LightingDevices,
            DeviceSymbol = new([10, 20, 4], [0, 1, 0], [0, 0, 1], normal, [symbol]),
        };
        device.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.LEVEL_PARAM, "Level",
            StorageType.ElementId, level));
        return RvtDocument.FromInfo(new RevitFileInfo { Elements = { view, device } });
    }

    private static string Draw(RvtDocument document, int scale)
    {
        var page = new PdfDocument().AddPage(new(500, 500));
        PlanPrinter.DrawDeviceSymbols(page, document, ViewId, LevelId, EmptyContent(), scale, 5, 5);
        return page.Content;
    }

    private static List<(double X1, double Y1, double X2, double Y2)> Lines(string content)
    {
        double Value(Group group) => double.Parse(group.Value, CultureInfo.InvariantCulture);
        return Regex.Matches(content, @"(-?[\d.]+) (-?[\d.]+) m (-?[\d.]+) (-?[\d.]+) l S")
            .Select(match => (Value(match.Groups[1]), Value(match.Groups[2]), Value(match.Groups[3]),
                Value(match.Groups[4])))
            .ToList();
    }

    private static PlanPrinter.PlanContent EmptyContent() =>
        new([], [], [], [], [], [], [], [], [], [], [], 0, 0, 304.8, 304.8);
}
