using System.Reflection;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The panel ids of a curtain grid are a count followed by element identifiers of the width of the file. The walk of a whole wall
/// block is out of reach of a small test, so the result of that walk is given to the reader ready made.</summary>
public class WideCurtainPanelIdsTests
{
    private const int WallClass = 362, GridClass = 901;

    private static byte[] Ids(int width, params long[] ids) =>
        [.. BitConverter.GetBytes((uint)ids.Length), .. ids.SelectMany(id => width == 8 ? BitConverter.GetBytes(id) : BitConverter.GetBytes((int)id))];

    /// <summary>A read of the wall whose late objects are one curtain grid with the given bytes in its panel list.</summary>
    private static TfBlockDeserializer.WallCompleteInputRead Read(params byte[][] panelLists)
    {
        var grids = panelLists.Select((bytes, index) => new TfBlockDeserializer.WallCompleteInputObject(index, GridClass, 0, 0, 0,
            [new TfBlockDeserializer.WallCompleteInputField(GridClass, "m_panelIds", 0, bytes.Length, bytes, [])])).ToList();
        var read = new TfBlockDeserializer.WallCompleteInputRead([], 0, 0, WallClass);
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(TfBlockDeserializer.WallCompleteInputRead).GetField("_input", flags)!
            .SetValue(read, new TfBlockDeserializer.OwnWallCompleteInputs(null!, grids, [], 0));
        typeof(TfBlockDeserializer.WallCompleteInputRead).GetField("_read", flags)!.SetValue(read, true);
        return read;
    }

    [Theory]
    [InlineData(4)]
    [InlineData(8)]
    public void ThePanelIdsAreReadInTheWidthOfTheFile(int width)
    {
        var read = Read(Ids(width, 1003, 0, 1005), Ids(width, 2001));
        using var scope = TfBlockDeserializer.UseFile(OwnLayoutScaffold.Same(width), null);
        Assert.Equal([1003, 0, 1005, 2001], TfBlockDeserializer.ExtractCurtainGridPanelIds([], 0, 0, WallClass, read));
    }

    /// <summary>A list of the other width is no list of the file: the length of the field is not what the count says.</summary>
    [Fact]
    public void AListOfFourByteIdentifiersIsNoPanelListOfAWideFile()
    {
        var read = Read(Ids(4, 1003, 1004));
        using var scope = TfBlockDeserializer.UseFile(OwnLayoutScaffold.Same(8), null);
        Assert.Null(TfBlockDeserializer.ExtractCurtainGridPanelIds([], 0, 0, WallClass, read));
    }

    [Fact]
    public void AnIdentifierAbove32BitsIsGivenItsKeyOfTheDocument()
    {
        const long wide = 0x1_0000_0009L;
        var ids = new ElementIdMap([new ElemTableLayout.Row(wide, wide, 0, 0, 0)]);
        var read = Read(Ids(8, wide, 1004));
        using var scope = TfBlockDeserializer.UseFile(OwnLayoutScaffold.Same(8), ids);
        var panels = TfBlockDeserializer.ExtractCurtainGridPanelIds([], 0, 0, WallClass, read);
        Assert.Equal([ids.Key(wide), 1004], panels);
        Assert.NotEqual(9, panels![0]);
    }

    /// <summary>The Revit 2022 read has no view: its lists hold four-byte identifiers.</summary>
    [Fact]
    public void ThePanelIdsOfAFileWithoutALayoutAreFourByteIdentifiers()
    {
        var read = Read(Ids(4, 1003, 1004));
        Assert.Equal([1003, 1004], TfBlockDeserializer.ExtractCurtainGridPanelIds([], 0, 0, WallClass, read));
        Assert.Null(TfBlockDeserializer.ExtractCurtainGridPanelIds([], 0, 0, WallClass, Read(Ids(8, 1003))));
    }
}
