using RvtIO.BuiltIns;
using RvtIO.Geometry.Meshing;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Pdf;
using RvtIO.Print;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The outline of a round member in a Consistent Colors view with edges: the silhouette and the rims print at
/// their full pen width over the transparent faces, and the joints between facets of one cylinder stay unstroked.</summary>
public class ShadedViewportCylinderEdgeTests
{
    private const int Category = (int)BuiltInCategory.OST_StructuralFoundation;

    private static void Add(Element element, BuiltInParameter id, StorageType storage, object value) =>
        element.Parameters.Add(BipHelpers.MakeBipParam((int)id, id.ToString(), storage, value));

    // A diamond column of four facets seen from the side: two facets face the viewer, meeting at x = 0, and the
    // silhouette runs at x = -1 and x = 1. The file keeps the facets without a mesh marker; their source face names
    // the cylinder half they came from.
    private static (Element View, RvtDocument Document) Scene(bool markFacets, int surfaces, double sweep,
        bool? hiddenCopyFirst)
    {
        var view = new Element { Id = 300, CategoryId = (int)BuiltInCategory.OST_Views, NativeRecordClass = 1005 };
        Add(view, BuiltInParameter.VIEW_NAME, StorageType.String, "Pile");
        Add(view, BuiltInParameter.VIEW_SCALE, StorageType.Integer, 100);
        view.ViewCrop = new(0, -10, 0, [1, 0, 0], [0, 0, 1], [0, 1, 0], -100, -100, 100, 100, false);
        view.OrthographicModelBounds = new([0, 0, 0], [[1, 0, 0], [0, 1, 0], [0, 0, 1]],
            [2, -2, 2, -2, 5, 0], [true, true, true, true, true, true]);
        view.HasSavedOrthographicProjection = true;
        view.OrthographicDisplay = new(surfaces, true, false, 0);

        double[][] corners = [[1, 0], [0, 1], [-1, 0], [0, -1]];
        double[][] ring(double z) => corners.Select(corner => new[] { corner[0], corner[1], z }).ToArray();
        double half = Math.Sqrt(0.5);
        double[][] normals = [[half, half, 0], [-half, half, 0], [-half, -half, 0], [half, -half, 0]];
        var faces = new List<GeoFace>
        {
            new() { PlaneSurface = true, Normal = [0, 0, -1], OuterVertices = [.. ring(1)] },
            new() { PlaneSurface = true, Normal = [0, 0, 1], OuterVertices = [.. ring(3)] },
        };
        for (int i = 0; i < 4; i++)
        {
            int next = (i + 1) % 4;
            faces.Add(new()
            {
                CurvedSurface = true, Normal = normals[i], GeometryNode = 11, RenderStyleId = 502,
                SourceFace = markFacets ? 11u + (uint)i / 2 : 0, AnalyticCylinderRadius = 1,
                AnalyticCylinderAxis = [0, 0, 1], AnalyticCylinderOrigin = [0, 0, 0],
                OuterVertices = [ring(1)[i], ring(1)[next], ring(3)[next], ring(3)[i]],
            });
        }
        if (hiddenCopyFirst is bool first)
        {
            var front = faces[4];
            faces.Insert(first ? 4 : 5, new GeoFace
            {
                CurvedSurface = true, Normal = front.Normal, GeometryNode = front.GeometryNode,
                RenderStyleId = front.RenderStyleId, SourceFace = front.SourceFace, AnalyticCylinderRadius = front.AnalyticCylinderRadius,
                AnalyticCylinderAxis = front.AnalyticCylinderAxis, AnalyticCylinderOrigin = front.AnalyticCylinderOrigin,
                OuterVertices = front.OuterVertices, GInfoFlags = 0x000882E4u,
            });
        }
        var pile = new Element
        {
            Id = 400, CategoryId = Category,
            Geometry = new()
            {
                Faces = faces,
                MeshNodes = [new GeometryNode(11, 0, [Half(11, 0, sweep), Half(12, Math.PI, sweep)], 1)],
            },
        };
        if (hiddenCopyFirst.HasValue) ElementBuilder.DeduplicateExactFaces(pile.Geometry!);
        var concrete = new Element { Id = 502 };
        Add(concrete, BuiltInParameter.MATERIAL_PARAM_COLOR, StorageType.Integer, 0x808080);
        Add(concrete, BuiltInParameter.MATERIAL_PARAM_TRANSPARENCY, StorageType.Integer, 50);
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [view, concrete, pile],
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
            {
                [51] = (Category, -1, 1, 1, 0x0000ff, -1),
            },
            PenWidthTable = (new Dictionary<int, double[]> { [100] = [1d / 864] }, []),
        });
        return (view, document);

        static BrFace Half(int marker, double phase, double sweep) => new()
        {
            Marker = marker, SurfaceKind = SurfaceKind.Cylinder, Loops = [],
            Cylinder = new CylinderSurface
            {
                Radius = 1, Origin = [0, 0, 0], Axis = [0, 0, 1], Ref = [1, 0, 0], UScale = 1,
                AngleLo = phase, AngleHi = phase + sweep, HeightLo = 1, HeightHi = 3, Outer = true,
            },
        };
    }

    private static PdfRasterImage Render(bool markFacets, int surfaces = 7, double sweep = Math.PI, bool? hiddenCopyFirst = null)
    {
        var (view, document) = Scene(markFacets, surfaces, sweep, hiddenCopyFirst);
        var page = new PdfDocument().AddPage(new PdfPageSize(200, 200));
        ShadedViewport.Render(page, document, view, 100, 100, 100);
        return Assert.IsType<PdfRasterImage>(Assert.Single(page.Images));
    }

    private static (byte Red, byte Green, byte Blue) Pixel(PdfRasterImage image, int x, int y)
    {
        int index = 3 * (y * image.Width + x);
        return (image.Rgb[index], image.Rgb[index + 1], image.Rgb[index + 2]);
    }

    [Fact]
    public void SilhouettePrintsAtFullPenWidthOverTheTransparentFace()
    {
        var image = Render(markFacets: true);
        int row = image.Height / 2;

        // The stroke is two pixels wide and centred on the silhouette, so its second pixel lies over the face.
        var (red, green, blue) = Pixel(image, 1, row);
        Assert.True(red >= 250 && green <= 5 && blue <= 5, $"silhouette over the face is ({red}, {green}, {blue})");
        (red, green, blue) = Pixel(image, image.Width - 2, row);
        Assert.True(red >= 250 && green <= 5 && blue <= 5, $"silhouette over the face is ({red}, {green}, {blue})");
    }

    [Fact]
    public void JointBetweenFacetsOfOneCylinderIsNotStroked()
    {
        var image = Render(markFacets: true);

        var (red, green, blue) = Pixel(image, image.Width / 2, image.Height / 2);
        Assert.True(green > 100 && blue > 100, $"the joint is ({red}, {green}, {blue})");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AHiddenCopyDoesNotChangeTheCylinderOutline(bool hiddenCopyFirst)
    {
        var expected = Render(markFacets: true);
        var actual = Render(markFacets: true, hiddenCopyFirst: hiddenCopyFirst);
        Assert.Equal(expected.Rgb, actual.Rgb);
    }

    [Fact]
    public void FacetsWithoutASourceFaceKeepTheirPlainShading()
    {
        var image = Render(markFacets: false);

        var (_, green, blue) = Pixel(image, 1, image.Height / 2);
        Assert.True(green > 100 && blue > 100, $"no outline expected, got green {green} blue {blue}");
    }

    // Two halves close the cylinder; two quarters leave it open, as the fillets of a rolled section are.
    [Theory]
    [InlineData(Math.PI, true)]
    [InlineData(Math.PI / 2, false)]
    public void RealisticViewOutlinesOnlyACylinderThatGoesAllTheWayRound(double sweep, bool outlined)
    {
        var image = Render(markFacets: true, surfaces: 8, sweep);

        var (_, green, blue) = Pixel(image, 1, image.Height / 2);
        Assert.Equal(outlined, green <= 5 && blue <= 5);
    }
}
