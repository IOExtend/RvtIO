using RvtIO.Parsing;
using Xunit;
using static RvtIO.Tests.OwnLayoutTestSupport;

namespace RvtIO.Tests;

/// <summary>The entries of a room colour scheme are read field by field in the order of the class the file stores (ColorFillData),
/// with the element identifiers of the file's width, and the three flags that make an entry usable are found by name.</summary>
public class OwnRoomColorFieldOrderTests
{
    private const int Storage = 3;

    private static List<TfBlockDeserializer.RoomColorEntry> Read(byte[] data)
    {
        var cursor = Cursor(data);
        var entries = (List<TfBlockDeserializer.RoomColorEntry>)Call("ReadRoomColorEntries", cursor)!;
        Assert.Equal(data.Length, PositionOf(cursor));
        return entries;
    }

    // The part of an entry that holds the name: caption is separate, the storage is [name][double][element id][int][storage kind].
    private static byte[] Storage2022(int width, string name, int kind) =>
        Bytes(Text(name), F64(0), Id(width, 5), I32(0), I32(kind));

    [Fact]
    public void AFileOfRevit2022KeepsTheOldOrderAndFourByteIdentifiers()
    {
        // caption, storage, colour, fill pattern, then byRange, colourManually, defaultCaption, hidden, inUse, placeholder
        byte[] entry = Bytes(Text("c"), Storage2022(4, "Office", Storage), U32(0x112233), Id(4, 77), [0, 9, 9, 0, 9, 0]);
        var read = Read(Bytes(U32(1), entry));

        Assert.Equal(new TfBlockDeserializer.RoomColorEntry("Office", 0x112233, 77), Assert.Single(read));
    }

    [Fact]
    public void AnEmptyOrAbsentListGivesNoEntries()
    {
        Assert.Empty(Read(U32(uint.MaxValue)));
        Assert.Empty(Read(U32(0)));
    }

    [Theory]
    [InlineData(8, 0, 0, 0, true)]
    [InlineData(8, 1, 0, 0, false)]
    [InlineData(8, 0, 1, 0, false)]
    [InlineData(8, 0, 0, 1, false)]
    [InlineData(4, 0, 0, 0, true)]
    public void TheFlagsAreTakenByNameWhereTheFileStoresThem(int width, byte byRange, byte hidden, byte placeholder, bool kept)
    {
        var shipped = Shipped();
        // the file puts the booleans first, then the colour data, the caption last, and has one boolean more than Revit 2022
        var own = WithFields(shipped, 687, fields => InOrder(fields, "m_isPlaceholder", "m_bIsLowest", "m_bHidden", "m_bByRange",
            "m_bInUse", "m_bColorManually", "m_bDefaultCaption", "m_fillPatternId", "m_color", "m_paramStorage", "m_caption"));
        // byte values in the order of the file; the ones nobody asks for are set so that a read by position would take them
        byte[] flags = [placeholder, 7, hidden, byRange, 7, 7, 7];
        byte[] entry = Bytes(flags, Id(width, 12), U32(0x00AABBCC), Storage2022(width, "Hall", Storage), Text("caption"));

        List<TfBlockDeserializer.RoomColorEntry> read;
        using (UseFile(own, width, shipped))
            read = Read(Bytes(U32(1), entry));

        if (kept) Assert.Equal(new TfBlockDeserializer.RoomColorEntry("Hall", 0xAABBCC, 12), Assert.Single(read));
        else Assert.Empty(read);
    }

    [Fact]
    public void ASecondEntryIsReadFromWhereTheFirstOneEndedInTheOrderOfTheFile()
    {
        var shipped = Shipped();
        var own = WithFields(shipped, 687, fields => InOrder(fields, "m_color", "m_paramStorage", "m_fillPatternId", "m_caption",
            "m_bByRange", "m_bColorManually", "m_bDefaultCaption", "m_bHidden", "m_bInUse", "m_isPlaceholder"));
        byte[] Entry(string name, uint color, int pattern) =>
            Bytes(U32(color), Storage2022(8, name, Storage), Id(8, pattern), Text(""), [0, 0, 0, 0, 0, 0]);

        List<TfBlockDeserializer.RoomColorEntry> read;
        using (UseFile(own, 8, shipped))
            read = Read(Bytes(U32(2), Entry("North", 0x010203, 31), Entry("South", 0x040506, 32)));

        Assert.Equal([new("North", 0x010203u, 31), new("South", 0x040506u, 32)], read);
    }

    [Theory]
    [InlineData(2, "Named", 0x010203u)]
    [InlineData(3, "Named", 0x1000000u)]
    [InlineData(3, "", 0x010203u)]
    public void AnEntryThatSelectsNothingIsDropped(int storage, string name, uint color)
    {
        byte[] entry = Bytes(Text(""), Storage2022(8, name, storage), U32(color), Id(8, 1), [0, 0, 0, 0, 0, 0]);
        List<TfBlockDeserializer.RoomColorEntry> read;
        using (UseFile(Shipped(), 8))
            read = Read(Bytes(U32(1), entry));
        Assert.Empty(read);
    }

    [Fact]
    public void AFieldTheReaderDoesNotKnowFailsTheRead()
    {
        var shipped = Shipped();
        // a field of another type than the byte flags of the file would be read as one of them if the name were not checked
        var own = WithFields(shipped, 687, fields => [.. fields, Field("m_scaleFactor", 7)]);
        byte[] entry = Bytes(Text(""), Storage2022(8, "Hall", Storage), U32(1), Id(8, 1), [0, 0, 0, 0, 0, 0], F64(1));
        using (UseFile(own, 8, shipped))
        {
            var failure = Assert.ThrowsAny<Exception>(() => Read(Bytes(U32(1), entry)));
            Assert.Equal("DecodeFail", failure.GetType().Name);
        }
    }
}
