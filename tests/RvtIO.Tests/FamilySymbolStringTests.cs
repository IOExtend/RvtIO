using RvtIO.BuiltIns;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

public class FamilySymbolStringTests
{
    [Fact]
    public void NumberThatIsNoBuiltInParameterIsNotTakenForTheKeyOfAString()
    {
        const int builtIn = (int)BuiltInParameter.ALL_MODEL_TYPE_COMMENTS;
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        // [length][text][-1][marker][zeros][-1][key]; -62645 heads a data type id in the same shape
        foreach (var (key, text) in new[] { (builtIn, "Note"), (-62645, "autodesk.spec.aec:number-1.0.0"), (100001, "Own") })
        {
            writer.Write(text.Length);
            writer.Write(System.Text.Encoding.Unicode.GetBytes(text));
            writer.Write(-1);
            writer.Write(0x0EB6);
            writer.Write(new byte[6]);
            writer.Write(-1);
            writer.Write(key);
        }
        writer.Write(new byte[8]);
        var block = bytes.ToArray();
        var strings = new Dictionary<uint, Dictionary<int, string>>();

        BlockParser.ExtractFamilySymbolStrings(block, 0, block.Length, 1, strings);

        Assert.Equal([builtIn, 100001], strings[1].Keys);
    }
}
