using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Pdf;
using RvtIO.Print;
using Xunit;

namespace RvtIO.Tests;

/// <summary>Framing members seen end-on in an elevation.</summary>
public class ElevationFramingEndTests
{
    private const int ViewId = 900, WebStyle = 137, ChordStyle = 800, Subcategory = 801, WebSubcategory = 802;
    private const int Framing = (int)BuiltInCategory.OST_StructuralFraming;

    [Theory]
    [InlineData(BuiltInCategory.OST_StructuralFraming, true)]
    [InlineData(BuiltInCategory.OST_GenericModel, false)]
    public void ThinEndOfAFramingMemberIsOutlined(BuiltInCategory category, bool drawn)
    {
        // A wall 1.2 mm thick and 152 mm long, as the section of a cold formed purlin has.
        var member = Member((int)category, Face(0, 0.5, 1, 1.004));

        var document = Document(member, detail: 2);
        var content = ElevationPrinter.Collect(document, "south", planeView: document.GetElement(ViewId),
            viewportScale: 100);

        // A view that draws nothing at all has no content.
        Assert.Equal(drawn, content?.Edges.Any(edge => edge.CategoryId == (int)category
            && Math.Abs(edge.X2 - edge.X1) > 100) == true);
    }

    [Theory]
    [InlineData(BuiltInCategory.OST_StructuralFraming, 2, false, true)]
    [InlineData(BuiltInCategory.OST_StructuralColumns, 2, false, true)]
    // The web line of this member is for Medium detail only.
    [InlineData(BuiltInCategory.OST_StructuralFraming, 3, false, false)]
    // The view turns off the subcategory of the line.
    [InlineData(BuiltInCategory.OST_StructuralFraming, 2, true, false)]
    [InlineData(BuiltInCategory.OST_GenericModel, 2, false, false)]
    public void MemberShowsTheLinesItsFamilyDrawsForTheViewDirection(BuiltInCategory category, int detail,
        bool subcategoryHidden, bool drawn)
    {
        var member = Member((int)category, Face(0, 0.3, 2, 2.1), Face(0, 0.3, 1, 1.1));
        var web = new ViewFacingLine([0.15, 2, 1.1], [0.15, 2, 2], [0, 1, 0], WebStyle, (3, 2));
        var medium = member.Geometry!;
        member.Geometry = new GeometryData { Faces = medium.Faces, ViewFacingLines = [web] };
        // The Medium body has no lines of its own.
        member.MediumGeometry = medium;
        var document = Document(member, detail, subcategoryHidden ? WebSubcategory : null);

        var content = Assert.IsType<ElevationPrinter.ElevationContent>(ElevationPrinter.Collect(document, "south",
            planeView: document.GetElement(ViewId), viewportScale: 100));

        Assert.Equal(drawn, content.Edges.Any(edge => edge.ViewLineStyleId == WebStyle));
    }

    [Theory]
    [InlineData(false)]
    // The view looks along one of the directions that hide the line.
    [InlineData(true)]
    public void MemberShowsTheSideLinesOfItsFamilyBetweenItsChords(bool alongHidden)
    {
        // The top chord is the first face of the member, which a family line names as its own.
        var member = Member(Framing, Face(0, 3, 2, 2.1), Face(0, 3, 1, 1.1));
        // The web lies behind the faces of the chords and runs into both of them.
        member.Geometry!.ViewFacingLines =
        [
            new([1, 2.2, 1.05], [2, 2.2, 2.05], [0, 0, 0], WebStyle, (3, 2),
                [alongHidden ? [0, 1, 0] : [1, 0, 0], [0, 0, 1]]),
        ];
        var document = Document(member, detail: 2);

        var content = Assert.IsType<ElevationPrinter.ElevationContent>(ElevationPrinter.Collect(document, "south",
            planeView: document.GetElement(ViewId), viewportScale: 100));

        var drawn = content.Edges.Where(edge => edge.ViewLineStyleId == WebStyle).ToList();
        if (alongHidden)
        {
            Assert.Empty(drawn);
            return;
        }
        var web = Assert.Single(drawn);
        Assert.Equal(1.1 * 304.8, Math.Min(web.Y1, web.Y2), 3);
        Assert.Equal(2 * 304.8, Math.Max(web.Y1, web.Y2), 3);
    }

    [Fact]
    public void SideLineRunningIntoTheViewIsHiddenWhereItPassesBehindAFace()
    {
        // A face two feet from the view plane over the heights 1 to 2, and a web that crosses its plane at height 1.5.
        var member = Member(Framing, Face(0, 3, 1, 2));
        member.Geometry!.ViewFacingLines =
        [
            new([1, 1, 1], [2, 3, 2], [0, 0, 0], WebStyle, (3, 2), [[1, 0, 0], [0, 0, 1]]),
        ];
        var document = Document(member, detail: 2);

        var content = Assert.IsType<ElevationPrinter.ElevationContent>(ElevationPrinter.Collect(document, "south",
            planeView: document.GetElement(ViewId), viewportScale: 100));

        var web = Assert.Single(content.Edges, edge => edge.ViewLineStyleId == WebStyle);
        Assert.Equal(304.8, Math.Min(web.Y1, web.Y2), 3);
        Assert.Equal(1.5 * 304.8, Math.Max(web.Y1, web.Y2), 0);
    }

    [Theory]
    [InlineData(BuiltInCategory.OST_StructuralFraming, true)]
    [InlineData(BuiltInCategory.OST_GenericModel, false)]
    public void FramingSubcategoryGeometryTakesTheSubcategoryPen(BuiltInCategory category, bool ownPen)
    {
        var chord = Face(0, 0.3, 2, 2.13);
        chord.GeometryStyle = ChordStyle;
        var member = Member((int)category, chord);
        var document = Document(member, detail: 2);
        var content = Assert.IsType<ElevationPrinter.ElevationContent>(ElevationPrinter.Collect(document, "south",
            planeView: document.GetElement(ViewId), viewportScale: 100));
        var page = new PdfDocument().AddPage(PdfPageSize.A3);

        ElevationPrinter.DrawContent(page, content, 100, 20, 20, document: document);

        // 0.5 mm is the subcategory's third pen; the category itself has the 0.1 mm first one.
        Assert.Equal(ownPen, page.Content.Contains("1.4173 w", StringComparison.Ordinal));
    }

    private static RvtDocument Document(Element member, int detail, int? hiddenCategory = null)
    {
        var view = new Element
        {
            Id = ViewId, ViewOrigin = [0, 0, 0], ViewDirection = [0, 1, 0],
            ViewHorizontalDirection = [1, 0, 0], ViewVerticalDirection = [0, 0, 1],
        };
        view.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.VIEW_DETAIL_LEVEL, "Detail",
            StorageType.Integer, detail));
        return RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { view, member },
            ViewHiddenCategories = hiddenCategory is { } hidden
                ? new Dictionary<int, HashSet<int>> { [ViewId] = [hidden] } : null,
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
            {
                [WebStyle] = (WebSubcategory, -1, 1, 1, 0, -3000010),
                [ChordStyle] = (Subcategory, -1, 1, 3, 0, -3000010),
            },
            PenWidthTable = (new Dictionary<int, double[]> { [100] = [0.1 / 304.8, 0.2 / 304.8, 0.5 / 304.8] }, []),
        });
    }

    private static Element Member(int category, params GeoFace[] faces) => new()
    {
        Id = 700, CategoryId = category, Geometry = new GeometryData { Faces = [.. faces] },
    };

    /// <summary>A rectangle two feet beyond the view plane that faces the viewer.</summary>
    private static GeoFace Face(double x0, double x1, double z0, double z1) => new()
    {
        PlaneSurface = true, Normal = [0, -1, 0],
        OuterVertices = [[x0, 2, z0], [x1, 2, z0], [x1, 2, z1], [x0, 2, z1]],
    };
}
