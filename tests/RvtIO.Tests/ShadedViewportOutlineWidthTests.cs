using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Pdf;
using RvtIO.Print;
using Xunit;

namespace RvtIO.Tests;

/// <summary>An edge of a face in a saved 3D view prints at its full pen width: half on the face and half over what lies
/// behind it, and not at all over what stands in front of it.</summary>
public class ShadedViewportOutlineWidthTests
{
    // The first category draws with a red pen, the second with a blue one.
    private const int Foundation = (int)BuiltInCategory.OST_StructuralFoundation;
    private const int Column = (int)BuiltInCategory.OST_StructuralColumns;
    private const int Concrete = 502;
    private const int Glass = 503;
    // The view is drawn at 1:100, so a foot is 3.048 mm on paper and the page anchor is the view origin.
    private const double Foot = 3.048;
    private const double Anchor = 100;
    // The pens are 1/216 ft wide on paper: several pixels of the picture.
    private const double HalfStroke = 304.8 / 216 / 2;

    private static void Add(Element element, BuiltInParameter id, StorageType storage, object value) =>
        element.Parameters.Add(BipHelpers.MakeBipParam((int)id, id.ToString(), storage, value));

    private static Element Face(int id, double[] normal, double[][] corners, int material = Concrete,
        int category = Foundation) => new()
    {
        Id = id, CategoryId = category,
        Geometry = new()
        {
            Faces =
            [
                new() { PlaneSurface = true, Normal = normal, RenderStyleId = material, OuterVertices = [.. corners] },
            ],
        },
    };

    // A plate facing the viewer, from x0 to x1 and z0 to z1, y feet behind the view origin plane.
    private static Element Plate(int id, double y, double x0, double x1, double z0, double z1, int material = Concrete,
        int category = Foundation) =>
        Face(id, [0, -1, 0], [[x0, y, z0], [x1, y, z0], [x1, y, z1], [x0, y, z1]], material, category);

    private sealed record Picture(PdfRasterImage Image, double Left, double Bottom, double Width, double Height)
    {
        // The colour at a point given in millimetres on the page; white outside the picture.
        public (int R, int G, int B) At(double x, double y)
        {
            int column = (int)Math.Floor((x - Left) * Image.Width / Width);
            int row = (int)Math.Floor((Bottom + Height - y) * Image.Height / Height);
            if (column < 0 || column >= Image.Width || row < 0 || row >= Image.Height) return (255, 255, 255);
            int index = 3 * (row * Image.Width + column);
            return (Image.Rgb[index], Image.Rgb[index + 1], Image.Rgb[index + 2]);
        }

        public bool Red(double x, double y) => At(x, y) is { R: > 160, G: < 100 };
    }

    private static Picture Render(double? cropLeft, params Element[] faces)
    {
        var view = new Element { Id = 300, CategoryId = (int)BuiltInCategory.OST_Views, NativeRecordClass = 1005 };
        Add(view, BuiltInParameter.VIEW_NAME, StorageType.String, "Plates");
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        view.ViewCrop = new(0, -10, 0, [1, 0, 0], [0, 0, 1], [0, 1, 0], cropLeft ?? -100, -100, 100, 100,
            cropLeft != null);
        view.HasSavedOrthographicProjection = true;
        view.OrthographicDisplay = new(7, true, false, 0);
        var concrete = new Element { Id = Concrete };
        Add(concrete, BuiltInParameter.MATERIAL_PARAM_COLOR, StorageType.Integer, 0x808080);
        var glass = new Element { Id = Glass };
        Add(glass, BuiltInParameter.MATERIAL_PARAM_COLOR, StorageType.Integer, 0x00ff00);
        Add(glass, BuiltInParameter.MATERIAL_PARAM_TRANSPARENCY, StorageType.Integer, 50);
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [view, concrete, glass, .. faces],
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
            {
                [51] = (Foundation, -1, 1, 1, 0x0000ff, -1),
                [52] = (Column, -1, 1, 1, 0xff0000, -1),
            },
            PenWidthTable = (new Dictionary<int, double[]> { [100] = [1d / 216] }, []),
        });
        var page = new PdfDocument().AddPage(new PdfPageSize(200, 200));
        var frame = ShadedViewport.Render(page, document, view, Anchor, Anchor, 100)!.Value;
        var image = Assert.IsType<PdfRasterImage>(Assert.Single(page.Images));
        return new(image, frame.X, frame.Y, frame.Width, frame.Height);
    }

    private static double X(double feet) => Anchor + feet * Foot;

    [Fact]
    public void OutlineOverAFartherFaceAndOverTheBackgroundHasBothHalves()
    {
        var picture = Render(null, Plate(400, 0, -1, 1, 1, 3), Plate(401, 2, -2, 2, 0, 2));

        double middle = X(1.5), outside = HalfStroke / 2;
        // The left edge of the near plate stands over the far plate, and over the background above it.
        Assert.True(picture.Red(X(-1) - outside, middle));
        Assert.True(picture.Red(X(-1) - outside, X(2.5)));
        Assert.False(picture.Red(X(-1) - 1.5 * HalfStroke, middle));
        // The outermost edge of the model keeps its outer half too.
        Assert.True(picture.Red(X(-2) - outside, X(0.5)));
    }

    [Fact]
    public void EdgeBehindAFaceStaysHidden()
    {
        var picture = Render(null, Plate(400, 0, -2, 2, 0, 4), Plate(401, 2, -1, 1, 1, 3));

        Assert.False(picture.Red(X(-1) - HalfStroke / 2, X(2)));
        Assert.False(picture.Red(X(-1) + HalfStroke / 2, X(2)));
    }

    [Fact]
    public void APaneInFrontTintsBothHalvesAlike()
    {
        var picture = Render(null, Plate(400, 2, -1, 1, 0, 4), Plate(401, 0, -3, 3, -1, 5, Glass));

        var inner = picture.At(X(-1) + HalfStroke / 2, X(2));
        Assert.Equal(inner, picture.At(X(-1) - HalfStroke / 2, X(2)));
        Assert.True(inner.G > 60, "the stroke shows through the pane's colour");
    }

    [Fact]
    public void TheNearerOfTwoOutlinesShows()
    {
        // The blue plate comes first and stands behind the red one; their left edges project onto one line.
        var picture = Render(null, Plate(400, 2, -1, 2, 0, 4, category: Column), Plate(401, 0, -1, 1, 0, 4));

        Assert.True(picture.Red(X(-1) - HalfStroke / 2, X(2)));
    }

    [Fact]
    public void AnEdgeSharedWithARecedingFaceIsNotInkedTwice()
    {
        // Markers far from the probe keep the pixel grid the same with and without the front face.
        Element[] markers = [Plate(410, 2, -6, -5, -1, 0), Plate(411, 2, 5, 6, 4, 5)];
        var side = Face(400, [-0.7071, -0.7071, 0], [[-3, 2, 0], [-1, 0, 0], [-1, 0, 4], [-3, 2, 4]]);
        var alone = Render(null, [side, .. markers]);
        var joined = Render(null, [side, Plate(401, 0, -1, 1, 0, 4), .. markers]);

        Assert.Equal(alone.Width, joined.Width);
        for (double x = X(-1) - 1.5 * HalfStroke; x < X(-1) - 0.2 * HalfStroke; x += 0.05)
            Assert.Equal(alone.At(x, X(2)), joined.At(x, X(2)));
    }

    [Fact]
    public void ACropStillEndsThePicture()
    {
        var picture = Render(-1.5, Plate(400, 0, -2, 2, 0, 4));

        Assert.Equal(X(-1.5), picture.Left, 6);
    }

    [Fact]
    public void APictureThinnerThanAPixelStaysSmall()
    {
        var picture = Render(2 - 1e-9, Plate(400, 0, -2, 2, 0, 4));

        Assert.True(picture.Image.Width < 20);
    }
}
