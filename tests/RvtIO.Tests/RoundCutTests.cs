using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Pdf;
using RvtIO.Print;
using Xunit;

namespace RvtIO.Tests;

/// <summary>A cylinder cut square to its axis prints as a circle, not as the polygon of its facets.</summary>
public class RoundCutTests
{
    private const int ViewId = 900, PipeId = 901, SymbolId = 902;
    private const double Radius = 0.15, Y = 3, Z = 5, Feet = 304.8;

    [Theory]
    [InlineData("own cylinder", true)]
    [InlineData("placed symbol", true)]
    [InlineData("no cylinder known", false)]
    [InlineData("another radius", false)]
    [InlineData("axis slanted to the cut", false)]
    [InlineData("two instances", false)]
    public void AddRoundCuts_FindsTheCentreOfChordsOnACylinderSquareToTheView(string source, bool round)
    {
        var geometry = new GeometryData { Faces = Facets(Y, Z, curved: true) };
        var elements = new List<Element>();
        switch (source)
        {
            case "placed symbol":
            case "two instances":
                // Placed facets carry no cylinder of their own: the symbol holds it in its own frame.
                geometry = new GeometryData { Faces = Facets(Y, Z, curved: false), Instances = [Placed()] };
                if (source == "two instances") geometry.Instances.Add(Placed());
                elements.Add(Symbol());
                break;
            case "no cylinder known": geometry.Faces = Facets(Y, Z, curved: false); break;
            case "another radius":
                foreach (var face in geometry.Faces) face.AnalyticCylinderRadius = 2 * Radius;
                break;
            case "axis slanted to the cut":
                foreach (var face in geometry.Faces) face.AnalyticCylinderAxis = [0.8, 0.6, 0];
                break;
        }
        var chord = (7, (Y + Radius) * Feet, Z * Feet, Y * Feet, (Z + Radius) * Feet);
        var circles = new Dictionary<int, (double X, double Y, double Radius)>();

        ElevationPrinter.AddRoundCuts(circles, RvtDocument.FromInfo(new RevitFileInfo { Elements = elements }),
            geometry, [chord], [0, 1, 0], [0, 0, 1], [-1, 0, 0]);

        if (!round) Assert.Empty(circles);
        else
        {
            var (index, circle) = Assert.Single(circles);
            Assert.Equal(7, index);
            Assert.Equal(Y * Feet, circle.X, 6);
            Assert.Equal(Z * Feet, circle.Y, 6);
            Assert.Equal(Radius * Feet, circle.Radius, 6);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Collect_KeepsTheCutOfAPlacedPipeOneEdgeToAChordAndStrokesItAsACircle(bool known)
    {
        // The section looks along -x and cuts at x = 0 a pipe of eight facets that runs along x. Its far end face
        // stands behind the cut and projects onto the cut chords.
        var view = new Element
        {
            Id = ViewId, CategoryId = (int)BuiltInCategory.OST_Views, ViewOrigin = [0, 0, 0], ViewDirection = [-1, 0, 0],
            ViewHorizontalDirection = [0, 1, 0], ViewVerticalDirection = [0, 0, 1],
        };
        var faces = Facets(Y, Z, curved: false);
        faces.Add(new GeoFace
        {
            OuterVertices = faces.Select(face => face.OuterVertices![0]).ToList(), Normal = [1, 0, 0], PlaneSurface = true,
        });
        var pipe = new Element
        {
            Id = PipeId, CategoryId = (int)BuiltInCategory.OST_StructuralFraming,
            Geometry = new GeometryData { Faces = faces, Instances = [Placed()] },
        };
        // A symbol of curved facets inks nothing itself. With a slanted axis it names no circle for this cut.
        var symbol = Symbol();
        if (!known)
            foreach (var face in symbol.Geometry!.Faces) face.AnalyticCylinderAxis = [0.8, 0.6, 0];
        var document = RvtDocument.FromInfo(new RevitFileInfo { Elements = [view, pipe, symbol] });

        var content = ElevationPrinter.Collect(document, "section", planeView: view)!;

        var cut = content.Edges.Where(edge => edge.IsCut).ToList();
        Assert.Equal(8, cut.Count);
        Assert.All(cut, edge => Assert.Equal(known, edge.Round != null));
        // Each facet spans an eighth of a turn, which six pieces of a forty-eighth cover.
        var stroked = cut.SelectMany(ElevationPrinter.AlongArc).ToList();
        Assert.Equal(known ? 48 : 8, stroked.Count);
        Assert.All(stroked, edge =>
        {
            Assert.Equal(known, edge.OnRound);
            Assert.Equal(Radius * Feet, Math.Sqrt(Math.Pow(edge.X1 - Y * Feet, 2) + Math.Pow(edge.Y1 - Z * Feet, 2)), 3);
            Assert.Equal(Radius * Feet, Math.Sqrt(Math.Pow(edge.X2 - Y * Feet, 2) + Math.Pow(edge.Y2 - Z * Feet, 2)), 3);
        });

        // The pieces are stroked with round ends, which close their joints.
        var page = new PdfDocument().AddPage(PdfPageSize.A4);
        ElevationPrinter.DrawContent(page, content, 10, 10, 10);
        Assert.Equal(known, page.Content.Contains("1 J", StringComparison.Ordinal));
    }

    // A flat face can end on the circle of a cylinder of the same element, as the flat of a half-round section does.
    [Fact]
    public void Collect_LeavesTheCutOfAFlatFaceStraight()
    {
        var view = new Element
        {
            Id = ViewId, CategoryId = (int)BuiltInCategory.OST_Views, ViewOrigin = [0, 0, 0], ViewDirection = [-1, 0, 0],
            ViewHorizontalDirection = [0, 1, 0], ViewVerticalDirection = [0, 0, 1],
        };
        var faces = Facets(Y, Z, curved: false).Take(4).ToList();
        faces.Add(new GeoFace
        {
            OuterVertices = [[-2, Y - Radius, Z], [2, Y - Radius, Z], [2, Y + Radius, Z], [-2, Y + Radius, Z]],
            Normal = [0, 0, -1], PlaneSurface = true,
        });
        var bar = new Element
        {
            Id = PipeId, CategoryId = (int)BuiltInCategory.OST_StructuralFraming,
            Geometry = new GeometryData { Faces = faces, Instances = [Placed()] },
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo { Elements = [view, bar, Symbol()] });

        var cut = ElevationPrinter.Collect(document, "section", planeView: view)!.Edges.Where(edge => edge.IsCut).ToList();

        Assert.Equal(5, cut.Count);
        var flat = Assert.Single(cut, edge => edge.Round == null);
        Assert.Equal(Z * Feet, flat.Y1, 3);
        Assert.Equal(Z * Feet, flat.Y2, 3);
    }
    private static GeoInstance Placed() => new() { SymbolId = SymbolId, Transform = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, Y, Z] };

    private static Element Symbol() =>
        new() { Id = SymbolId, Geometry = new GeometryData { Faces = Facets(0, 0, curved: true) } };

    // Eight facets of a pipe along x about (y, z). A curved one carries the cylinder it was cut from.
    private static List<GeoFace> Facets(double y, double z, bool curved) => Enumerable.Range(0, 8).Select(i =>
    {
        double[] At(double x, int corner) =>
            [x, y + Radius * Math.Cos(corner * Math.PI / 4), z + Radius * Math.Sin(corner * Math.PI / 4)];
        double middle = (i + 0.5) * Math.PI / 4;
        var face = new GeoFace
        {
            OuterVertices = [At(-2, i), At(2, i), At(2, i + 1), At(-2, i + 1)],
            Normal = [0, Math.Cos(middle), Math.Sin(middle)],
        };
        if (curved)
            (face.CurvedSurface, face.AnalyticCylinderOrigin, face.AnalyticCylinderAxis, face.AnalyticCylinderRadius)
                = (true, [-2, y, z], [1, 0, 0], Radius);
        return face;
    }).ToList();
}
