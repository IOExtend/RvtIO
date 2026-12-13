using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Pdf;
using RvtIO.Print;
using Xunit;

namespace RvtIO.Tests;

/// <summary>A saved 3D view closes a solid that its section box cuts through with a face on the box.</summary>
public class ShadedViewportSectionCapTests
{
    private const int Duct = (int)BuiltInCategory.OST_DuctCurves;
    private const int Wall = (int)BuiltInCategory.OST_Walls;
    private const int Metal = 502;
    private const int Paint = 503;

    private static GeoFace Quad(int material, double[] normal, params double[][] corners) =>
        new() { PlaneSurface = true, Normal = normal, RenderStyleId = material, OuterVertices = [.. corners] };

    // The four faces of a bar along x, facing out of it; a facing of -1 makes them the walls of a bore.
    private static List<GeoFace> Sides(double x0, double x1, double y0, double y1, double z0, double z1,
        int material = Metal, int facing = 1) =>
    [
        Quad(material, [0, 0, -facing], [x0, y0, z0], [x0, y1, z0], [x1, y1, z0], [x1, y0, z0]),
        Quad(material, [0, 0, facing], [x0, y0, z1], [x1, y0, z1], [x1, y1, z1], [x0, y1, z1]),
        Quad(material, [0, -facing, 0], [x0, y0, z0], [x1, y0, z0], [x1, y0, z1], [x0, y0, z1]),
        Quad(material, [0, facing, 0], [x0, y1, z0], [x0, y1, z1], [x1, y1, z1], [x1, y1, z0]),
    ];

    private static List<GeoFace> Box(double x0, double x1, double y0, double y1, double z0, double z1) =>
    [
        .. Sides(x0, x1, y0, y1, z0, z1),
        Quad(Metal, [-1, 0, 0], [x0, y0, z0], [x0, y0, z1], [x0, y1, z1], [x0, y1, z0]),
        Quad(Metal, [1, 0, 0], [x1, y0, z0], [x1, y1, z0], [x1, y1, z1], [x1, y0, z1]),
    ];

    private static double Area(List<double[]> ring)
    {
        double x = 0, y = 0, z = 0;
        for (int i = 0; i < ring.Count; i++)
        {
            var a = ring[i];
            var b = ring[(i + 1) % ring.Count];
            x += a[1] * b[2] - a[2] * b[1];
            y += a[2] * b[0] - a[0] * b[2];
            z += a[0] * b[1] - a[1] * b[0];
        }
        return Math.Sqrt(x * x + y * y + z * z) / 2;
    }

    [Theory]
    [InlineData(1, 0, 0, 4)]
    [InlineData(0, 1, 0, 4)]
    [InlineData(0, 0, 1, 4)]
    [InlineData(0, 0, -1, 4)]
    [InlineData(1, 1, 0, 5.6568542494923806)]
    public void ASolidCutByAPlaneGetsAFaceOnIt(double x, double y, double z, double area)
    {
        double length = Math.Sqrt(x * x + y * y + z * z);
        double[] outward = [x / length, y / length, z / length];
        // The plane passes through the middle of the box.
        double offset = outward[0] + outward[1] + outward[2];

        var (rings, material) = Assert.Single(ShadedViewport.SectionCaps(Box(0, 2, 0, 2, 0, 2), outward, offset));

        Assert.Equal(Metal, material);
        var outline = Assert.Single(rings);
        Assert.Equal(area, Area(outline), 9);
        Assert.All(outline, point =>
            Assert.Equal(offset, point[0] * outward[0] + point[1] * outward[1] + point[2] * outward[2], 9));
    }

    // A square tube along x with a square bore.
    private static List<GeoFace> Tube(double x0, double x1) =>
        [.. Sides(x0, x1, -1.5, 1.5, 0, 3), .. Sides(x0, x1, -0.5, 0.5, 1, 2, facing: -1)];

    [Fact]
    public void AHollowSolidKeepsItsOpening()
    {
        var (rings, _) = Assert.Single(ShadedViewport.SectionCaps(Tube(0, 2), [1, 0, 0], 1));

        Assert.Equal(2, rings.Count);
        Assert.Equal(9, Area(rings[0]), 9);
        Assert.Equal(1, Area(rings[1]), 9);
    }

    [Theory]
    // Apart, one inside the other and across each other.
    [InlineData(3, 4, 0, 1)]
    [InlineData(0.5, 1.5, 0.5, 1.5)]
    [InlineData(1, 2.8, 0.5, 1.5)]
    public void EachSolidOfAnElementGetsItsOwnFace(double y0, double y1, double z0, double z1)
    {
        List<GeoFace> pair = [.. Box(0, 2, 0, 2, 0, 2), .. Box(0, 2, y0, y1, z0, z1)];

        var caps = ShadedViewport.SectionCaps(pair, [1, 0, 0], 1);

        Assert.Equal(2, caps.Count);
        Assert.All(caps, cap => Assert.Single(cap.Rings));
        Assert.Equal(4 + (y1 - y0) * (z1 - z0), caps.Sum(cap => Area(cap.Rings[0])), 9);
    }

    [Theory]
    [InlineData("whole")]
    [InlineData("removed")]
    [InlineData("open surface")]
    [InlineData("two materials")]
    public void NoFaceWhereThereIsNoClosedCutOfOneMaterial(string variant)
    {
        List<GeoFace> faces = variant switch
        {
            "open surface" => [Box(0, 2, 0, 2, 0, 2)[0]],
            "two materials" => [.. Sides(0, 2, 0, 2, 0, 2).Take(3), .. Sides(0, 2, 0, 2, 0, 2, Paint).Skip(3)],
            _ => Box(0, 2, 0, 2, 0, 2),
        };
        double offset = variant switch { "whole" => 3, "removed" => -1, _ => 1 };

        Assert.Empty(ShadedViewport.SectionCaps(faces, [1, 0, 0], offset));
    }

    // Renders a view that looks along y at 1:100 with a section box, and returns the colour at x and z in feet.
    private static Func<double, double, (int R, int G, int B)>? Render(int category, List<GeoFace> faces,
        double[] offsets, bool[] active)
    {
        var view = new Element { Id = 300, CategoryId = (int)BuiltInCategory.OST_Views, NativeRecordClass = 1005 };
        view.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.VIEW_SCALE, "Scale", StorageType.Integer, 100));
        view.ViewCrop = new(0, -10, 0, [1, 0, 0], [0, 0, 1], [0, 1, 0], -100, -100, 100, 100, false);
        view.HasSavedOrthographicProjection = true;
        view.OrthographicDisplay = new(7, true, false, 0);
        view.OrthographicModelBounds = new([0, 0, 0], [[1, 0, 0], [0, 1, 0], [0, 0, 1]], offsets, active);
        var metal = new Element { Id = Metal };
        metal.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.MATERIAL_PARAM_COLOR, "Color",
            StorageType.Integer, 0x808080));
        var bar = new Element { Id = 400, CategoryId = category, Geometry = new() { Faces = faces } };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [view, metal, bar],
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
            {
                [51] = (Duct, -1, 1, 1, 0x0000ff, -1),
                [52] = (Wall, -1, 1, 1, 0x0000ff, -1),
                [53] = (Wall, -1, 2, 1, 0x0000ff, -1),
            },
            PenWidthTable = (new Dictionary<int, double[]> { [100] = [1d / 216] }, []),
        });
        var page = new PdfDocument().AddPage(new PdfPageSize(200, 200));

        var frame = ShadedViewport.Render(page, document, view, 100, 100, 100);

        if (page.Images.Count == 0) return null;
        var image = Assert.IsType<PdfRasterImage>(Assert.Single(page.Images));
        var (left, bottom, width, height) = frame!.Value;
        return (x, z) =>
        {
            int column = (int)Math.Floor((100 + x * 3.048 - left) * image.Width / width);
            int row = (int)Math.Floor((bottom + height - (100 + z * 3.048)) * image.Height / height);
            int index = 3 * (row * image.Width + column);
            return (image.Rgb[index], image.Rgb[index + 1], image.Rgb[index + 2]);
        };
    }

    private static bool Inked((int R, int G, int B) color) => color is { R: > 160, G: < 100 };

    [Theory]
    [InlineData(Duct, true)]
    // Revit cuts walls and shows the layers on the cut, which are not drawn.
    [InlineData(Wall, false)]
    public void TheViewDrawsTheFaceOfACategoryRevitNeverCuts(int category, bool drawn)
    {
        // The section box removes the front half of the bar.
        var at = Render(category, Box(-1, 1, 0, 2, 0, 2), [9, -9, 9, 1, 9, -9],
            [false, false, false, true, false, false]);

        if (!drawn)
        {
            Assert.Null(at);
            return;
        }
        Assert.Equal((128, 128, 128), at!(0, 1));
        // Its outline has the pen of the category.
        Assert.True(Inked(at(-1, 1)));
        Assert.True(Inked(at(0, 0)));
    }

    // Neither the faces nor the face on the section box: what remains of the faces after a cut, or a placed copy of it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheViewLeavesOutASolidOfAnEarlierState(bool placed)
    {
        var faces = Box(-1, 1, 0, 2, 0, 2);
        foreach (var face in faces)
            if (placed) face.PlacedFromRetired = true;
            else face.GInfoFlags = 0x8204;

        Assert.Null(Render(Duct, faces, [9, -9, 9, 1, 9, -9], [false, false, false, true, false, false]));
    }

    [Fact]
    public void ASecondPlaneOfTheBoxDoesNotStrokeAcrossAnOpening()
    {
        // The tube runs along the view. The box removes its front half and everything above the middle of its bore.
        List<GeoFace> tube = [.. Tube(0, 2).Select(face => Quad(Metal, [face.Normal[1], face.Normal[0], face.Normal[2]],
            [.. face.OuterVertices!.Select(point => new[] { point[1], point[0], point[2] })]))];

        var at = Render(Duct, tube, [9, -9, 9, 1, 1.5, -9], [false, false, false, true, true, false])!;

        Assert.Equal((128, 128, 128), at(-1, 0.5));
        // The lines of the second plane end at the bore.
        Assert.True(Inked(at(-1, 1.45)));
        Assert.True(Inked(at(1, 1.45)));
        Assert.False(Inked(at(0, 1.45)));
    }
}
