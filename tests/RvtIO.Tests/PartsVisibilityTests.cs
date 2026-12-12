using RvtIO.BuiltIns;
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
    private const int WallType = 50;

    private static GeoFace Quad(double[] normal, params double[][] corners) =>
        new() { PlaneSurface = true, Normal = normal, OuterVertices = [.. corners] };

    private static GeometryData Box(double x0, double x1, double y0, double y1, double z0, double z1) => new()
    {
        Faces =
        [
            Quad([0, 0, -1], [x0, y0, z0], [x0, y1, z0], [x1, y1, z0], [x1, y0, z0]),
            Quad([0, 0, 1], [x0, y0, z1], [x1, y0, z1], [x1, y1, z1], [x0, y1, z1]),
            Quad([0, -1, 0], [x0, y0, z0], [x1, y0, z0], [x1, y0, z1], [x0, y0, z1]),
            Quad([0, 1, 0], [x0, y1, z0], [x0, y1, z1], [x1, y1, z1], [x1, y1, z0]),
            Quad([-1, 0, 0], [x0, y0, z0], [x0, y0, z1], [x0, y1, z1], [x0, y1, z0]),
            Quad([1, 0, 0], [x1, y0, z0], [x1, y1, z0], [x1, y1, z1], [x1, y0, z1]),
        ],
    };

    private static Element Solid(int id, int category, double x0, double x1, double y0 = 0, double y1 = 1) => new()
    {
        Id = id,
        CategoryId = category,
        Geometry = Box(x0, x1, y0, y1, 0, 10),
        BoundingBox = [x0, y0, 0, x1, y1, 10],
    };

    private static Element WallOf(int id, double x0, double x1, double y0 = 0, double y1 = 1)
    {
        var wall = Solid(id, Wall, x0, x1, y0, y1);
        wall.TypeId = WallType;
        return wall;
    }

    private static Element PartOf(int id, double x0, double x1, string type = "CL_W1", bool excluded = false,
        double y0 = 0, double y1 = 1)
    {
        var part = Solid(id, Parts, x0, x1, y0, y1);
        part.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.DPART_ORIGINAL_CATEGORY_ID,
            "Original Category", StorageType.Integer, Wall));
        part.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.DPART_ORIGINAL_TYPE,
            "Original Type", StorageType.String, type));
        if (excluded)
            part.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.DPART_EXCLUDED, "Excluded",
                StorageType.Integer, 1));
        return part;
    }

    private static Element View(int? mode)
    {
        var view = new Element { Id = 900 };
        if (mode is int value)
            view.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.VIEW_PARTS_VISIBILITY,
                "Parts Visibility", StorageType.Integer, value));
        return view;
    }

    private static RvtDocument Document(params Element[] elements) => RvtDocument.FromInfo(new RevitFileInfo
    {
        Elements = [new Element { Id = WallType, Name = "CL_W1" }, .. elements],
    });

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
    public void AWallFilledByItsPartsIsDividedAndAnotherWallOfTheTypeIsNot()
    {
        var document = Document(WallOf(1, 0, 10), WallOf(2, 20, 30),
            PartOf(11, 0, 5), PartOf(12, 5, 10), PartOf(13, 20, 21));

        Assert.Equal([1], PartsVisibility.DividedElements(document).Order());
    }

    [Fact]
    public void APartOfAnotherTypeDoesNotDivideTheWall()
    {
        var document = Document(WallOf(1, 0, 10), PartOf(11, 0, 5, "CL_W2"), PartOf(12, 5, 10, "CL_W2"));

        Assert.Empty(PartsVisibility.DividedElements(document));
    }

    [Fact]
    public void APartDividedAgainGivesWayToItsParts()
    {
        // The wall was divided into one part, and that part again into two.
        var document = Document(WallOf(1, 0, 10), PartOf(11, 0, 10), PartOf(12, 0, 4), PartOf(13, 4, 10));

        Assert.Equal([1, 11], PartsVisibility.DividedElements(document).Order());
    }

    [Fact]
    public void ASmallPartInsideTheBoxOfALargerOneDoesNotDivideIt()
    {
        // A slanted part's box reaches over a small part of the wall next to it.
        var document = Document(PartOf(11, 0, 10, y0: 0, y1: 10), PartOf(12, 2, 3, y0: 0, y1: 1));

        Assert.Empty(PartsVisibility.DividedElements(document));
    }

    [Theory]
    [InlineData(PartsVisibility.ShowPartsOnly, false, true)]
    [InlineData(PartsVisibility.ShowOriginalOnly, true, false)]
    [InlineData(PartsVisibility.ShowPartsAndOriginal, false, false)]
    public void EachModeHidesWhatRevitHides(int mode, bool partHidden, bool wallHidden)
    {
        var wall = WallOf(1, 0, 10);
        var other = WallOf(2, 20, 30);
        var part = PartOf(11, 0, 5);
        var excluded = PartOf(12, 5, 10, excluded: true);
        var document = Document(wall, other, part, excluded);

        Assert.Equal(partHidden, PartsVisibility.Hides(document, mode, part));
        Assert.Equal(wallHidden, PartsVisibility.Hides(document, mode, wall));
        // An excluded part is never drawn, and a wall that was not divided always is.
        Assert.True(PartsVisibility.Hides(document, mode, excluded));
        Assert.False(PartsVisibility.Hides(document, mode, other));
    }

    [Fact]
    public void TheVolumeOfABoxIsItsLengthTimesWidthTimesHeight() =>
        Assert.Equal(2 * 3 * 10, PartsVisibility.SolidVolume(Solid(1, Wall, 1, 3, 0, 3)), 9);
}
