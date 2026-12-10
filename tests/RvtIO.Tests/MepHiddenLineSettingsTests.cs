using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

public class MepHiddenLineSettingsTests
{
    [Fact]
    public void MepHiddenLineSettings_ReadsTheOneSettingsRecord()
    {
        var records = new Dictionary<uint, TfBlockDeserializer.NativeParams> { [70] = Record(70, 1, 142) };

        var settings = ElementBuilder.MepHiddenLineSettings(records);

        Assert.Equal(new(true, 142, 0.25, 0.5, 0.75), settings);
    }

    [Theory]
    [InlineData("off")]
    [InlineData("second record")]
    [InlineData("other owner")]
    [InlineData("draw out of range")]
    [InlineData("no line style")]
    [InlineData("no gap")]
    [InlineData("negative gap")]
    [InlineData("gap not finite")]
    public void MepHiddenLineSettings_ReadsNothingItCannotTrust(string change)
    {
        var record = Record(70, 1, 142);
        var records = new Dictionary<uint, TfBlockDeserializer.NativeParams> { [70] = record };
        switch (change)
        {
            case "off": record.Fields["2391:m_drawHiddenLine"] = 0; break;
            case "second record": records[71] = Record(71, 1, 142); break;
            case "other owner": record.Fields["m_id"] = 71; break;
            case "draw out of range": record.Fields["2391:m_drawHiddenLine"] = 2; break;
            case "no line style": record.Fields.Remove("2391:m_lineStyleId"); break;
            case "no gap": record.DoubleFields.Remove("2391:m_outsideGap"); break;
            case "negative gap": record.DoubleFields["2391:m_insideGap"] = -0.1; break;
            case "gap not finite": record.DoubleFields["2391:m_singleLineGap"] = double.NaN; break;
        }

        var settings = ElementBuilder.MepHiddenLineSettings(records);

        if (change == "off") Assert.Equal(new(false, 142, 0.25, 0.5, 0.75), settings);
        else Assert.Null(settings);
    }

    private static TfBlockDeserializer.NativeParams Record(int id, int draw, int lineStyle)
    {
        var record = new TfBlockDeserializer.NativeParams();
        record.Fields["m_id"] = id;
        record.Fields["2391:m_drawHiddenLine"] = draw;
        record.Fields["2391:m_lineStyleId"] = lineStyle;
        record.DoubleFields["2391:m_insideGap"] = 0.25;
        record.DoubleFields["2391:m_outsideGap"] = 0.5;
        record.DoubleFields["2391:m_singleLineGap"] = 0.75;
        return record;
    }
}
