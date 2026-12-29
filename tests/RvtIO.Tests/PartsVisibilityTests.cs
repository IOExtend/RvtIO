using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Parsing;
using RvtIO.Model;
using RvtIO.Print;
using Xunit;

namespace RvtIO.Tests;

/// <summary>A view that shows parts draws them in place of the element they divide, and a view that shows the original
/// leaves the parts out.</summary>
public class PartsVisibilityTests
{
    private const int Wall = (int)BuiltInCategory.OST_Walls;
    private const int Parts = (int)BuiltInCategory.OST_Parts;

    private static GeometryData Shape() => new()
    {
        Faces = [new() { PlaneSurface = true, Normal = [0, 0, 1], OuterVertices = [[0, 0, 0], [1, 0, 0], [1, 1, 0]] }],
    };

    private static Element WallOf(int id) => new() { Id = id, CategoryId = Wall, Geometry = Shape() };

    private static Element PartOf(int id, bool excluded = false, bool drawable = true)
    {
        var part = new Element { Id = id, CategoryId = Parts, Geometry = drawable ? Shape() : null };
        if (excluded)
            part.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.DPART_EXCLUDED, "Excluded",
                StorageType.Integer, 1));
        return part;
    }

    private static Element Maker(int id, params int[] divided) => new() { Id = id, PartDividedElementIds = divided };

    private static Element View(int? mode)
    {
        var view = new Element { Id = 900 };
        if (mode is int value)
            view.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.VIEW_PARTS_VISIBILITY,
                "Parts Visibility", StorageType.Integer, value));
        return view;
    }

    private static RvtDocument Document(params Element[] elements) =>
        RvtDocument.FromInfo(new RevitFileInfo { Elements = [.. elements] });

    [Theory]
    [InlineData(0, PartsVisibility.ShowPartsOnly)]
    [InlineData(1, PartsVisibility.ShowOriginalOnly)]
    [InlineData(2, PartsVisibility.ShowPartsAndOriginal)]
    [InlineData(-1, PartsVisibility.ShowOriginalOnly)]
    [InlineData(null, PartsVisibility.ShowOriginalOnly)]
    public void AViewShowsTheOriginalUnlessItSavesAnotherMode(int? saved, int mode) =>
        Assert.Equal(mode, PartsVisibility.Mode(View(saved)));

    [Fact]
    public void AViewOfPartsThatHidesThePartsCategoryShowsTheOriginal()
    {
        Assert.Equal(PartsVisibility.ShowOriginalOnly, PartsVisibility.Mode(View(0), new HashSet<int> { Parts }));
        Assert.Equal(PartsVisibility.ShowPartsOnly, PartsVisibility.Mode(View(0), new HashSet<int> { Wall }));
        Assert.Equal(PartsVisibility.ShowPartsAndOriginal, PartsVisibility.Mode(View(2), new HashSet<int> { Parts }));
    }

    [Fact]
    public void OnlyTheElementsAPartMakerNamesAreDivided()
    {
        // The second wall lies where the first does and is of the same kind, but no part maker divides it.
        var document = Document(WallOf(1), WallOf(2), PartOf(11), Maker(21, 1));

        Assert.Equal([1], PartsVisibility.DividedElements(document).Order());
    }

    [Fact]
    public void APartDividedAgainGivesWayToItsParts()
    {
        // The part that was divided again never prints, so it needs no geometry.
        var wall = WallOf(1);
        var document = Document(wall, PartOf(11, drawable: false), PartOf(12), PartOf(13),
            Maker(21, 1), Maker(22, 11));

        Assert.Equal([1, 11], PartsVisibility.DividedElements(document).Order());
        Assert.True(PartsVisibility.Hides(document, PartsVisibility.ShowPartsOnly, wall));
    }

    [Fact]
    public void AViewOfPartsKeepsTheOriginalsAloneWhenAPartHasNoGeometry()
    {
        var wall = WallOf(1);
        var part = PartOf(11);
        var document = Document(wall, part, PartOf(12, drawable: false), Maker(21, 1));

        Assert.False(PartsVisibility.Hides(document, PartsVisibility.ShowPartsOnly, wall));
        Assert.True(PartsVisibility.Hides(document, PartsVisibility.ShowPartsOnly, part));
        Assert.False(PartsVisibility.Hides(document, PartsVisibility.ShowPartsAndOriginal, part));
    }

    [Fact]
    public void AnExcludedPartNeedsNoGeometry()
    {
        var wall = WallOf(1);
        var document = Document(wall, PartOf(11), PartOf(12, excluded: true, drawable: false), Maker(21, 1));

        Assert.True(PartsVisibility.Hides(document, PartsVisibility.ShowPartsOnly, wall));
    }

    [Theory]
    [InlineData(PartsVisibility.ShowPartsOnly, false, true)]
    [InlineData(PartsVisibility.ShowOriginalOnly, true, false)]
    [InlineData(PartsVisibility.ShowPartsAndOriginal, false, false)]
    public void EachModeHidesWhatRevitHides(int mode, bool partHidden, bool wallHidden)
    {
        var wall = WallOf(1);
        var other = WallOf(2);
        var part = PartOf(11);
        var excluded = PartOf(12, excluded: true);
        var document = Document(wall, other, part, excluded, Maker(21, 1));

        Assert.Equal(partHidden, PartsVisibility.Hides(document, mode, part));
        Assert.Equal(wallHidden, PartsVisibility.Hides(document, mode, wall));
        // An excluded part is never drawn, and a wall that was not divided always is.
        Assert.True(PartsVisibility.Hides(document, mode, excluded));
        Assert.False(PartsVisibility.Hides(document, mode, other));
    }

    // The Revit 2022 layout of a part maker: the Element fields, then m_dividedElementIds as written and m_sketchId.
    private static TfBlockDeserializer.NativeParams? ReadPartMaker(Action<BinaryWriter> dividedElements)
    {
        using var payload = new MemoryStream();
        using var w = new BinaryWriter(payload);
        for (int pointer = 0; pointer < 9; pointer++) w.Write(0u); // parameter sets, steps, cells, document access
        w.Write(100);                                             // m_id
        for (int id = 0; id < 7; id++) w.Write(-1);
        w.Write(new byte[3]);                                     // flags
        dividedElements(w);
        w.Write(-1);                                              // m_sketchId
        using var block = new MemoryStream();
        using var b = new BinaryWriter(block);
        uint size = (uint)payload.Length + 2;
        b.Write(100); b.Write(0u); b.Write(size); b.Write((ushort)2899);
        b.Write(payload.ToArray()); b.Write(size);
        return TfBlockDeserializer.ExtractParams(block.ToArray(), 0, size, 2899);
    }

    [Fact]
    public void APartMakerNamesTheElementsOfItsDocumentThatItDivides()
    {
        var read = ReadPartMaker(w =>
        {
            w.Write(2u);
            w.Write(40); w.Write(-1);
            w.Write(41); w.Write(7); // element 7 of the linked model of instance 41
        });
        Assert.NotNull(read);
        var state = new ParsingState();
        state.NativeParams[100] = read;
        var maker = new Element { Id = 100 };

        ElementBuilder.ApplyNativeParams(new RevitFileInfo { Elements = [maker] }, state);

        Assert.Equal([40], maker.PartDividedElementIds!);
    }

    [Fact]
    public void APartMakerWithTheEmptyArrayMarkerDividesNothing()
    {
        var read = ReadPartMaker(w => w.Write(uint.MaxValue));

        Assert.NotNull(read);
        Assert.Null(read.PartDividedElementIds);
    }

    [Theory]
    [InlineData(4)] // Revit 2019 to 2023 other than 2022
    [InlineData(8)] // Revit 2024 and later
    public void APartMakerReadByTheFileSchemaNamesTheElementsOfItsDocumentThatItDivides(int idBytes)
    {
        SchemaField id = idBytes == 8 ? new("m_id64", 11, 0, 0, null, null, null, null) : new("m_id", 4, 0, 0, null, null, null, null);
        var schema = new SchemaDocument
        {
            Classes =
            [
                new(1, "Identifier", 0, 1, [id], []),
                new(2, "ElementId", 0, 1, [new("m_id", 14, 0, 0, null, 1, null, null)], []),
                new(3, "ForeignElemRef", 0, 1, [id], []),
                new(4, "RoomBoundingItem", 0, 1,
                    [new("m_linkInstOrHostId", 14, 0, 0, null, 2, null, null), new("m_linkRef", 14, 0, 0, null, 3, null, null)], []),
                new(5, "PartMaker", 0, 1, [new("m_dividedElementIds", 14, 0x50, 0, null, 4, null, null)], []),
            ],
        };
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        void Id(long value)
        {
            if (idBytes == 8) writer.Write(value);
            else writer.Write((int)value);
        }
        writer.Write((ushort)5);
        writer.Write(3u);
        Id(40); Id(-1);
        Id(41); Id(7); // element 7 of the linked model of instance 41
        Id(42); Id(-1);
        var block = stream.ToArray();
        var reader = new WideNativeParams(schema);
        var walk = reader.Walker.Run(block, 0, block.Length, 5);

        Assert.True(walk.Exact, walk.Error);
        Assert.Equal([40, 42], reader.Build(walk, 5)!.PartDividedElementIds);
    }
}
