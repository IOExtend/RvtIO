using RvtIO.Families;
using RvtIO.Internal;
using RvtIO.Meshes;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>Paint on a piece that a face splitter parts off a face of a combination: which piece a mark names, and that each type
/// draws it between the lines of the splitters, where the type puts them.</summary>
public class FamilySplitPaintTests
{
    private const long Width = 100, Cut = 101, Cross = 102, Reach = 103, Near = 104;
    private const int Combination = 60, Paint = 8, OtherPaint = 9;
    private const string Unknown = "unsupported-construct";

    // The history of a face: 5 a face of a member, 20 a part with an edge, 21 what is left. Splitter 71 makes 30 and 31 of face 3,
    // splitter 72 makes 40 and 41 of 31.
    private static List<FamilySplitMark>? Marks(params (long Tag, int Material)[] painted) => FamilyRelationReader.SplitMarks(
        new Dictionary<long, (List<long> Keys, int? Splitter)>
        {
            [3] = ([5, 1, 0], null), [30] = ([20, 3, 11], 71), [31] = ([21, 3, -1], 71), [40] = ([20, 31, -12], 72), [41] = ([21, 31, -1], 72),
            [50] = ([20, 99, 11], 71), [60] = ([7, 1, 0], null), [61] = ([20, 60, 13], 71), [70] = ([20, 70, 13], 71), [80] = ([20, 3, 14], null),
        }, painted);

    [Fact]
    public void AMarkIsReadBackThroughTheStepsToTheFaceOfAMember()
    {
        // Tag 9 is in no step: the mark paints nothing.
        var marks = Marks((30, Paint), (41, OtherPaint), (9, Paint))!;

        Assert.Equal([(Paint, 3), (OtherPaint, 3)], marks.Select(mark => (mark.Material, mark.Face)));
        Assert.Equal([71], marks[0].Splitters);
        Assert.Equal([72, 71], marks[1].Splitters);
    }

    [Theory]
    [InlineData(3)] // a whole face, here one that is parted
    [InlineData(31)] // a piece that is parted again
    [InlineData(50)] // of a piece no step made
    [InlineData(60)] // made by a step that is not known
    [InlineData(61)] // of such a piece
    [InlineData(70)] // of itself
    [InlineData(80)] // by a step of no splitter
    public void AMarkWhoseStepsAreNotKnownIsNotRead(long tag) => Assert.Null(Marks((30, Paint), (tag, Paint)));

    // A combination without a history tells of no mark that it paints nothing.
    [Fact]
    public void AMarkOfACombinationWithoutAHistoryIsNotRead() =>
        Assert.Null(FamilyRelationReader.SplitMarks(new Dictionary<long, (List<long> Keys, int? Splitter)>(), [(30, Paint)]));

    // A frame from 0 to 4 with a hole from 1 to 3 and a block apart from it. Two lines cross its left side at y `Cut` and `Cross`, and
    // the piece between them is painted. Where they change places there are again two pieces with both lines along them, but the
    // piece the marks named is the rest of the frame.
    [SkippableFact]
    public void TwoLinesAcrossARingThatChangePlacesAreRefusedAsInCSharp()
    {
        FamilyVariable[] variables =
        [
            new(0, true), new(4, true), new(1, true), new(3, true), // the frame: 0-1 and its hole 2-3, along both axes
            new(6, true), new(7, true), new(1.5, false), new(2.5, false), // the block 4-5, the lines 6 and 7
        ];
        FamilyExtrusion Form(int id, params int[][] squares) => new(id, [.. squares.Select(square => (IReadOnlyList<FamilyVertex>)
            [new(square[0], square[0], -1), new(square[1], square[0], -1), new(square[1], square[1], -1), new(square[0], square[1], -1)])],
            2, 0, 2, new Dictionary<FamilyFaceKey, int>(), null, null);
        var model = new FamilyModel(variables, [new([new(6, 1)], Cut, 1, 0, 80), new([new(7, 1)], Cross, 1, 0, 81)], [Form(50, [0, 1], [2, 3]), Form(51, [4, 5])])
        {
            Combinations = [new(Combination, [50, 51])
            {
                Paint = [new(2, [new(new(0, 6, 2), new(2, 6, 2), 0, 1), new(new(0, 7, 2), new(2, 7, 2), 0, 1)], [(Paint, [0, 1])])],
            }],
        };
        var stored = new GeoFace([0, 0, 1], [0, 0, 1])
        {
            OuterVertices = Rectangle(0, 0, 4, 4), InnerVertices = [Rectangle(1, 1, 3, 3)], NestedRenderStyleId = 7,
            SurfaceRegions = [new SurfaceMaterialRegion(Paint, Rectangle(0, 1.5, 1, 2.5), [])],
        };
        var prepared = Told(model, stored)!;
        (long, double)[] wider = [(Cut, 1.25), (Cross, 2.75)], swapped = [(Cut, 2.5), (Cross, 1.5)];

        AssertPainted(prepared, wider, (Paint, 1.5));
        Assert.Equal(Unknown, Shape(prepared, swapped).Refusal?.Code);
        Assert.Equal(["", Unknown], FamilyTypeProgramTests.AssertSame(prepared, wider, swapped));
    }

    // The same frame with a line across each side at y 2: what is above both is painted. Each is placed by a relation of its own, so
    // which of the two stands further is a rounding that a type gives another sign.
    [SkippableFact]
    public void TwoLinesOnOneLineThatDifferByARoundingArePainted()
    {
        FamilyVariable[] variables =
        [
            new(0, true), new(4, true), new(1, true), new(3, true), new(6, true), new(7, true), new(2, false), new(2 + 1e-12, false),
        ];
        FamilyExtrusion Form(int id, params int[][] squares) => new(id, [.. squares.Select(square => (IReadOnlyList<FamilyVertex>)
            [new(square[0], square[0], -1), new(square[1], square[0], -1), new(square[1], square[1], -1), new(square[0], square[1], -1)])],
            2, 0, 2, new Dictionary<FamilyFaceKey, int>(), null, null);
        var model = new FamilyModel(variables, [new([new(6, 1)], Cut, 1, 0, 80), new([new(7, 1)], Cross, 1, 0, 81)], [Form(50, [0, 1], [2, 3]), Form(51, [4, 5])])
        {
            Combinations = [new(Combination, [50, 51])
            {
                Paint = [new(2, [new(new(0, 6, 2), new(2, 6, 2), 0, 1), new(new(3, 7, 2), new(1, 7, 2), 0, 1)], [(Paint, [0, 1])])],
            }],
        };
        var stored = new GeoFace([0, 0, 1], [0, 0, 1])
        {
            OuterVertices = Rectangle(0, 0, 4, 4), InnerVertices = [Rectangle(1, 1, 3, 3)], NestedRenderStyleId = 7,
            SurfaceRegions = [new SurfaceMaterialRegion(Paint, [[0, 2, 1], [1, 2, 1], [1, 3, 1], [3, 3, 1], [3, 2, 1], [4, 2, 1], [4, 4, 1], [0, 4, 1]], [])],
        };
        var prepared = Told(model, stored)!;
        (long, double)[] same = [(Cut, 2), (Cross, 2)], other = [(Cut, 1.5 + 1e-12), (Cross, 1.5)], apart = [(Cut, 1.5), (Cross, 2.5)];

        AssertPainted(prepared, same, (Paint, 6));
        AssertPainted(prepared, other, (Paint, 7));
        Assert.Equal(Unknown, Shape(prepared, apart).Refusal?.Code);
        Assert.Equal(["", "", Unknown], FamilyTypeProgramTests.AssertSame(prepared, same, other, apart));
    }

    // The same frame with a line across its left side and one across its top: the corner between them is painted. Where both go to the
    // opposite sides, there are again two pieces with both lines along them, and what was the corner is the rest.
    [SkippableFact]
    public void TwoLinesThatGoToTheOppositeSidesOfARingAreRefusedAsInCSharp()
    {
        FamilyVariable[] variables =
        [
            new(0, true), new(4, true), new(1, true), new(3, true), new(6, true), new(7, true), new(2, true),
            new(0, false), new(1, false), new(3, false), new(4, false), // the line along x 7-8, the line along y 9-10
        ];
        FamilyExtrusion Form(int id, params int[][] squares) => new(id, [.. squares.Select(square => (IReadOnlyList<FamilyVertex>)
            [new(square[0], square[0], -1), new(square[1], square[0], -1), new(square[1], square[1], -1), new(square[0], square[1], -1)])],
            2, 0, 2, new Dictionary<FamilyFaceKey, int>(), null, null);
        FamilyEquation[] equations = [new([new(7, 1)], Cut, 1, 0, 80), new([new(8, 1)], Cross, 1, 0, 81), new([new(9, 1)], Reach, 1, 0, 82), new([new(10, 1)], Near, 1, 0, 83)];
        var model = new FamilyModel(variables, equations, [Form(50, [0, 1], [2, 3]), Form(51, [4, 5])])
        {
            Combinations = [new(Combination, [50, 51])
            {
                Paint = [new(2, [new(new(7, 6, 2), new(8, 6, 2), 0, 1), new(new(6, 9, 2), new(6, 10, 2), 1, 1)], [(Paint, [0, 1])])],
            }],
        };
        var stored = new GeoFace([0, 0, 1], [0, 0, 1])
        {
            OuterVertices = Rectangle(0, 0, 4, 4), InnerVertices = [Rectangle(1, 1, 3, 3)], NestedRenderStyleId = 7,
            SurfaceRegions = [new SurfaceMaterialRegion(Paint, [[0, 2, 1], [1, 2, 1], [1, 3, 1], [2, 3, 1], [2, 4, 1], [0, 4, 1]], [])],
        };
        var prepared = Told(model, stored)!;
        (long, double)[] saved = [(Cut, 0), (Cross, 1), (Reach, 3), (Near, 4)], opposite = [(Cut, 3), (Cross, 4), (Reach, 0), (Near, 1)];

        AssertPainted(prepared, saved, (Paint, 3));
        Assert.Equal(Unknown, Shape(prepared, opposite).Refusal?.Code);
        Assert.Equal(["", Unknown], FamilyTypeProgramTests.AssertSame(prepared, saved, opposite));
    }

    // The corner as above, with the line along y drawn from the outer side inwards. At the opposite corner each line starts on the
    // same side of the other as before; only the ends tell that the corner is now the rest.
    [SkippableFact]
    public void TwoLinesWhoseEndsChangeSidesAreRefusedAsInCSharp()
    {
        FamilyVariable[] variables =
        [
            new(0, true), new(4, true), new(1, true), new(3, true), new(6, true), new(7, true),
            new(0, false), new(1, false), new(2, false), // the line along x: 6-7 at y 8
            new(4, false), new(3, false), new(2, false), // the line along y: 9-10 at x 11
        ];
        FamilyExtrusion Form(int id, params int[][] squares) => new(id, [.. squares.Select(square => (IReadOnlyList<FamilyVertex>)
            [new(square[0], square[0], -1), new(square[1], square[0], -1), new(square[1], square[1], -1), new(square[0], square[1], -1)])],
            2, 0, 2, new Dictionary<FamilyFaceKey, int>(), null, null);
        FamilyEquation[] equations = [.. Enumerable.Range(6, 6).Select(at => new FamilyEquation([new(at, 1)], 200 + at, 1, 0, 80 + at))];
        var model = new FamilyModel(variables, equations, [Form(50, [0, 1], [2, 3]), Form(51, [4, 5])])
        {
            Combinations = [new(Combination, [50, 51])
            {
                Paint = [new(2, [new(new(6, 8, 2), new(7, 8, 2), 0, 1), new(new(11, 9, 2), new(11, 10, 2), 1, -1)], [(Paint, [0, 1])])],
            }],
        };
        var stored = new GeoFace([0, 0, 1], [0, 0, 1])
        {
            OuterVertices = Rectangle(0, 0, 4, 4), InnerVertices = [Rectangle(1, 1, 3, 3)], NestedRenderStyleId = 7,
            SurfaceRegions = [new SurfaceMaterialRegion(Paint, [[0, 2, 1], [1, 2, 1], [1, 3, 1], [2, 3, 1], [2, 4, 1], [0, 4, 1]], [])],
        };
        var prepared = Told(model, stored)!;
        (long, double)[] At(params double[] places) => [.. places.Select((place, i) => (206L + i, place))];
        (long, double)[] saved = At(0, 1, 2, 4, 3, 2), opposite = At(3, 4, 0.5, 1, 0, 3.5);

        AssertPainted(prepared, saved, (Paint, 3));
        Assert.Equal(Unknown, Shape(prepared, opposite).Refusal?.Code);
        Assert.Equal(["", Unknown], FamilyTypeProgramTests.AssertSame(prepared, saved, opposite));
    }

    [SkippableFact]
    public void TwoSplittersWithOneLineArePaintedAsInCSharp()
    {
        var model = Frame(false, [(Paint, [0, 1])]);
        var combination = model.Combinations[0];
        var line = combination.Paint[0].Lines[0];
        model = model with { Combinations = [combination with { Paint = [combination.Paint[0] with { Lines = [line, line with { }] }] }] };
        var prepared = Told(model, Top((Paint, Rectangle(0, 1, 4, 2))))!;

        AssertPainted(prepared, Type(cut: 0.5), (Paint, 6));
        Assert.Equal([""], FamilyTypeProgramTests.AssertSame(prepared, Type(cut: 0.5)));
    }

    // The painted floor of a recess and that of another in one plane bound no solid that would tell them apart where a type fills or
    // sinks one of them; and where a void spares one of two solids that lie in one another, the face of the cut one is not there.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APaintedPieceWhoseSolidIsNotKnownIsNotTold(bool spared)
    {
        FamilyVariable[] variables = [new(0, true), new(8, true), new(3, true), new(1, true), new(2, true), new(4, true), new(-1, true), new(9, true)];
        FamilyExtrusion Box(int id, int x0, int x1, int y0, int y1, int bottom, int top) => new(id,
            [[new(x0, y0, -1), new(x1, y0, -1), new(x1, y1, -1), new(x0, y1, -1)]], 2, bottom, top, new Dictionary<FamilyFaceKey, int>(), null, null);
        // A slab with a recess from x 1 to 3; or a slab with a shorter one in it, whose top is left where the void takes the other's.
        FamilyExtrusion[] forms = spared
            ? [Box(50, 0, 1, 0, 2, 0, 3), Box(51, 0, 5, 0, 2, 0, 3), Box(52, 6, 7, 6, 7, 6, 7)]
            : [Box(50, 0, 1, 0, 2, 0, 4), Box(52, 3, 2, 0, 2, 3, 7)];
        var model = new FamilyModel(variables, [], forms)
        {
            Combinations = [new(Combination, [.. forms.Select(form => form.ElementId)])
            {
                Voids = [52], Spared = spared ? [(51, 52)] : [],
                Paint = [new(2, [new(new(0, 4, 3), new(1, 4, 3), 0, 1)], [(Paint, [0])])],
            }],
        };
        double left = spared ? 0 : 1, right = spared ? 4 : 3;
        var stored = new GeoFace([0, 0, 1], [0, 0, 1])
        {
            OuterVertices = Rectangle(left, 0, right, 3), NestedRenderStyleId = 7,
            SurfaceRegions = [new SurfaceMaterialRegion(Paint, Rectangle(left, 2, right, 3), [])],
        };

        Assert.Null(Told(model, stored));
    }

    // Two slabs side by side with their tops in one plane and a block on the right one; a line parts what is seen of that plane. A
    // type that puts the block on the left slab leaves as many pieces with the line along them, but of the slab without the mark.
    [SkippableFact]
    public void APieceOfAnotherMemberInThePlaneOfAPaintIsRefusedAsInCSharp()
    {
        FamilyVariable[] variables =
        [
            new(0, true), new(4, true), new(8, true), new(2, true), new(1, true), new(4, false), new(8, false), // the block 5-6
        ];
        FamilyExtrusion Form(int id, int from, int to, int bottom, int top) => new(id, [[new(from, 0, -1), new(to, 0, -1), new(to, 3, -1), new(from, 3, -1)]],
            2, bottom, top, new Dictionary<FamilyFaceKey, int>(), null, null);
        var model = new FamilyModel(variables, [new([new(5, 1)], Near, 1, 0, 80), new([new(6, 1)], Reach, 1, 0, 81)],
            [Form(50, 0, 1, 0, 4), Form(51, 1, 2, 0, 4), Form(52, 5, 6, 4, 3)])
        {
            Combinations = [new(Combination, [50, 51, 52]) { Paint = [new(2, [new(new(0, 4, 4), new(2, 4, 4), 0, 1)], [(Paint, [0])])] }],
        };
        var stored = new GeoFace([0, 0, 1], [0, 0, 1])
        {
            OuterVertices = Rectangle(0, 0, 4, 2), NestedRenderStyleId = 7, SurfaceRegions = [new SurfaceMaterialRegion(Paint, Rectangle(0, 1, 4, 2), [])],
        };
        var prepared = Told(model, stored)!;
        (long, double)[] saved = [(Near, 4), (Reach, 8)], over = [(Near, 0), (Reach, 4)];

        AssertPainted(prepared, saved, (Paint, 4));
        Assert.Equal(Unknown, Shape(prepared, over).Refusal?.Code);
        Assert.Equal(["", Unknown], FamilyTypeProgramTests.AssertSame(prepared, saved, over));
    }

    // A slab from (0, 0, 0) to (width, 2, 1) and a block from x 1 to 2 and from y `reach` to 3, up to z 2, joined. A line parts
    // the top of the slab along x at y `cut`; with a second line, that at x `cross` parts the piece below the first.
    private static FamilyModel Frame(bool second, (int Material, int[] Lines)[] marks, double cut = 1, double reach = 2)
    {
        FamilyVariable[] variables =
        [
            new(0, true), new(4, false), new(0, true), new(2, true), new(1, true), // the slab: x 0-1, y 2-3, z 0 and 4
            new(1, true), new(2, true), new(reach, false), new(3, true), new(2, true), // the block: x 5-6, y 7-8, z 0 and 9
            new(cut, false), new(3, false), // the lines
        ];
        FamilyEquation[] equations = [.. new[] { (1, Width), (10, Cut), (11, Cross), (7, Reach) }
            .Select((held, i) => new FamilyEquation([new(held.Item1, 1)], held.Item2, 1, 0, 80 + i))];
        FamilyExtrusion Box(int id, int x0, int x1, int y0, int y1, int top) => new(id,
            [[new(x0, y0, -1), new(x1, y0, -1), new(x1, y1, -1), new(x0, y1, -1)]], 2, 0, top, new Dictionary<FamilyFaceKey, int>(), null, null);
        FamilySplitLine[] lines = [new(new(0, 10, 4), new(1, 10, 4), 0, 1), new(new(11, 10, 4), new(11, 2, 4), 1, -1)];
        return new FamilyModel(variables, equations, [Box(50, 0, 1, 2, 3, 4), Box(51, 5, 6, 7, 8, 9)])
        {
            Combinations = [new(Combination, [50, 51])
            {
                Paint = [new(2, second ? lines : lines[..1], [.. marks.Select(mark => (mark.Material, (IReadOnlyList<int>)mark.Lines))])],
            }],
        };
    }

    private static List<double[]> Rectangle(double x0, double y0, double x1, double y1) => [[x0, y0, 1], [x1, y0, 1], [x1, y1, 1], [x0, y1, 1]];

    private static GeoFace Top(params (int Material, List<double[]> Outer)[] regions) => new([0, 0, 1], [0, 0, 1])
    {
        OuterVertices = Rectangle(0, 0, 4, 2), NestedRenderStyleId = 7,
        SurfaceRegions = [.. regions.Select(region => new SurfaceMaterialRegion(region.Material, region.Outer, []))],
    };

    // The family with its painted pieces told by the regions the file stores; null where they are not.
    private static FamilyPreparation? Told(FamilyModel model, params GeoFace[] stored)
    {
        var prepared = FamilyTypeProgramTests.Cut(model, _ => 7);
        return ElementMeshes.WithToldPaint(model, new Dictionary<long, double>(), prepared.Faces!,
            new Dictionary<int, IReadOnlyList<GeoFace>> { [Combination] = stored }, FamilyTypeProgramTests.MaterialOf) is { } told
            ? prepared with { Model = told } : null;
    }

    private static (long, double)[] Type(double width = 4, double cut = 1, double cross = 3, double reach = 2) =>
        [(Width, width), (Cut, cut), (Cross, cross), (Reach, reach)];

    // The area by material and the refusal of a type.
    private static (Dictionary<int, double>? Areas, RvtFamilyRefusal? Refusal, double Volume) Shape(FamilyPreparation prepared, (long Id, double Value)[] type)
    {
        var shape = ElementMeshes.ComputeShape(prepared, null, type.ToDictionary(item => item.Id, item => item.Value), FamilyTypeProgramTests.MaterialOf, 0);
        if (shape.Elements == null) return (null, shape.Refusal, 0);
        double volume = 0;
        var areas = new Dictionary<int, double>();
        foreach (var mesh in Assert.Single(shape.Elements).Meshes)
            for (int i = 0; i < mesh.Indices.Length; i += 3)
            {
                double[] P(int corner) => mesh.Positions[(3 * mesh.Indices[corner])..(3 * mesh.Indices[corner] + 3)];
                double[] a = P(i), b = P(i + 1), c = P(i + 2), u = [b[0] - a[0], b[1] - a[1], b[2] - a[2]], v = [c[0] - a[0], c[1] - a[1], c[2] - a[2]];
                double[] n = [u[1] * v[2] - u[2] * v[1], u[2] * v[0] - u[0] * v[2], u[0] * v[1] - u[1] * v[0]];
                areas[mesh.MaterialId] = areas.GetValueOrDefault(mesh.MaterialId) + Math.Sqrt(n.Sum(x => x * x)) / 2;
                volume += (a[0] * n[0] + a[1] * n[1] + a[2] * n[2]) / 6;
            }
        return (areas, null, volume);
    }

    private static void AssertPainted(FamilyPreparation prepared, (long, double)[] type, params (int Material, double Area)[] painted)
    {
        var (areas, refusal, volume) = Shape(prepared, type);
        Assert.Null(refusal);
        foreach (var (material, area) in painted) Assert.Equal(area, areas![material], 1e-9);
        // The paint parts faces and changes neither what the form fills nor how much of it shows.
        var model = prepared.Model!;
        var (bare, _, filled) = Shape(prepared with { Model = model with { Combinations = [model.Combinations[0] with { Paint = [] }] } }, type);
        Assert.Equal([7], bare!.Keys);
        Assert.Equal(bare[7], areas!.Values.Sum(), 1e-9);
        Assert.Equal(filled, volume, 1e-9);
    }

    // A mark on a number that no face or region of the stored shape has paints nothing; without the numbers, or on a number the
    // stored shape has without that material, the paint is not told.
    [Fact]
    public void AMarkOnAPieceTheStoredShapeDoesNotHaveIsLeftOut()
    {
        var model = Frame(false, [(Paint, [0]), (OtherPaint, [0])]);
        var combination = model.Combinations[0];
        FamilyModel Marked(params int?[] tags) => model with
        {
            Combinations = [combination with { Paint = [combination.Paint[0] with { Tags = tags }] }],
        };
        GeoFace Numbered() => new([0, 0, 1], [0, 0, 1])
        {
            OuterVertices = Rectangle(0, 0, 4, 2), NestedRenderStyleId = 7, GInfoFlags = 0, GInfoTag = 3,
            SurfaceRegions =
            [
                new SurfaceMaterialRegion(Paint, Rectangle(0, 1, 4, 2), []) { Tag = 40 },
                new SurfaceMaterialRegion(7, Rectangle(0, 0, 4, 1), []) { Tag = 43 },
            ],
        };

        Assert.NotNull(Told(Marked(40, 41), Numbered()));
        Assert.Null(Told(Marked(40, 43), Numbered()));
        Assert.Null(Told(Marked(40, null), Numbered()));
        var unnumbered = Numbered();
        unnumbered.GInfoFlags = null;
        Assert.Null(Told(Marked(40, 41), unnumbered));
    }

    // Where a mark is left out, a type has to have every piece as the saved state has it, also a piece no mark names: otherwise it
    // may have the piece of that number.
    [SkippableFact]
    public void ATypeWithAnotherPieceWhereAMarkIsLeftOutIsRefusedAsInCSharp()
    {
        var model = Frame(false, [(Paint, [0]), (OtherPaint, [0])]);
        var top = Top((Paint, Rectangle(0, 1, 4, 2)), (7, Rectangle(0, 0, 4, 1)));
        (top.GInfoFlags, top.GInfoTag) = (0, 3);
        top.SurfaceRegions = [top.SurfaceRegions![0] with { Tag = 40 }, top.SurfaceRegions[1] with { Tag = 43 }];
        var combination = model.Combinations[0];
        var prepared = Told(model with { Combinations = [combination with { Paint = [combination.Paint[0] with { Tags = [40, 41] }] }] }, top)!;
        var paint = Assert.Single(prepared.Model!.Combinations[0].Paint);
        Assert.Equal(2, paint.Whole.Count);
        AssertPainted(prepared, Type(width: 6), (Paint, 6));
        Assert.Equal(["", ""], FamilyTypeProgramTests.AssertSame(prepared, Type(), Type(width: 6)));

        // The pieces as they would be saved had the unpainted one lain under another solid: the count and the painted piece agree.
        var other = paint with { Whole = [.. paint.Whole.Select(along => paint.Regions[0].Along.SequenceEqual(along) ? along : [.. along.SkipLast(1), 1])] };
        var changed = prepared with
        {
            Model = prepared.Model with { Combinations = [prepared.Model.Combinations[0] with { Paint = [other] }] },
        };
        Assert.Equal(FamilySplitPaint.Unknown, Shape(changed, Type()).Refusal);
        Assert.Equal([Unknown], FamilyTypeProgramTests.AssertSame(changed, Type()));
    }

    // The mark names the same line for both sides: the region the file stores tells which it paints.
    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void ThePaintedPieceFollowsTheLineAsInCSharp(bool above)
    {
        var stored = above ? Top((Paint, Rectangle(0, 1, 4, 2)), (7, Rectangle(0, 0, 4, 1))) : Top((Paint, Rectangle(0, 0, 4, 1)), (7, Rectangle(0, 1, 4, 2)));
        var prepared = Told(Frame(false, [(Paint, [0])]), stored)!;

        AssertPainted(prepared, Type(), (Paint, 4));
        AssertPainted(prepared, Type(width: 6, cut: 0.25), (Paint, above ? 6 * 1.75 : 6 * 0.25));
        // The block reaches into the piece above the line and leaves it one.
        AssertPainted(prepared, Type(cut: 0.5, reach: 1), (Paint, above ? 4 * 1.5 - 1 : 4 * 0.5));
        Assert.Equal(["", "", ""], FamilyTypeProgramTests.AssertSame(prepared, Type(), Type(width: 6, cut: 0.25), Type(cut: 0.5, reach: 1)));
    }

    // Where the line parts no face, or the block stands across it and parts more pieces than the file has, which piece is painted
    // is not known.
    [SkippableFact]
    public void ATypeThatPartsTheFacesOtherwiseIsRefusedAsInCSharp()
    {
        var prepared = Told(Frame(false, [(Paint, [0])]), Top((Paint, Rectangle(0, 1, 4, 2))))!;
        (long, double)[][] types = [Type(cut: 2), Type(cut: 2.5), Type(cut: 0), Type(reach: 0.5), Type(reach: 1), Type(width: 1.5)];

        Assert.All(types[..5], type => Assert.Equal(FamilySplitPaint.Unknown, Shape(prepared, type).Refusal));
        Assert.Equal([.. Enumerable.Repeat(Unknown, 5), ""], FamilyTypeProgramTests.AssertSame(prepared, types));
    }

    // The block on the slab and past its back: the line on its underside, which looks the other way, parts no piece of the top; and a
    // block that lies across the slab parts the painted piece where the line does not reach.
    [SkippableFact]
    public void ALineOnAFaceThatLooksTheOtherWayAndAPieceNoLineReachesAreRefusedAsInCSharp()
    {
        var top = Top((Paint, Rectangle(0, 1, 4, 2)));
        var model = Frame(false, [(Paint, [0])]);
        var over = Told(model with { Extrusions = [model.Extrusions[0], model.Extrusions[1] with { Start = 4 }] }, top)!;
        AssertPainted(over, Type(), (Paint, 4));
        Assert.Equal(["", Unknown], FamilyTypeProgramTests.AssertSame(over, Type(), Type(cut: 2.5)));

        FamilyVariable[] variables = [.. model.Variables];
        (variables[5], variables[6], variables[8]) = (new(-1, true), new(9, true), new(3, false));
        var across = Told(model with { Variables = variables, Equations = [.. model.Equations, new([new(8, 1)], Near, 1, 0, 90)] }, top)!;
        AssertPainted(across, [.. Type(), (Near, 3)], (Paint, 4));
        Assert.Equal(["", Unknown], FamilyTypeProgramTests.AssertSame(across, [.. Type(), (Near, 3)], [.. Type(reach: 1.4), (Near, 1.6)]));
    }

    // The block has its top in the plane of the slab's: a line on the edge between them parts neither, and one that has gone over to
    // the block parts a face the mark does not name.
    [SkippableFact]
    public void ALineThatLeavesItsFaceForAnotherInThePlaneIsRefusedAsInCSharp()
    {
        var model = Frame(false, [(Paint, [0])]);
        FamilyVariable[] variables = [.. model.Variables];
        model = model with { Equations = [.. model.Equations, new([new(9, 1)], Near, 1, 0, 90)] };
        variables[9] = new(2, false);
        var below = Told(model with { Variables = variables }, Top((Paint, Rectangle(0, 0, 4, 1))))!;
        Assert.Equal(["", Unknown], FamilyTypeProgramTests.AssertSame(below, [.. Type(), (Near, 2)], [.. Type(cut: 2), (Near, 1)]));

        variables = [.. variables];
        variables[9] = new(1, false);
        var level = Told(model with { Variables = variables }, Top((Paint, Rectangle(0, 1, 4, 2))))!;
        AssertPainted(level, [.. Type(cut: 0.5), (Near, 1)], (Paint, 6));
        Assert.Equal(["", Unknown], FamilyTypeProgramTests.AssertSame(level, [.. Type(), (Near, 1)], [.. Type(cut: 2.5), (Near, 1)]));
    }

    // Which run of a line parts the painted piece is known only while the line parts as often as in the saved state.
    [SkippableFact]
    public void ATypeWhereALineRunsBetweenOtherPiecesIsRefusedAsInCSharp()
    {
        var prepared = Told(Frame(false, [(Paint, [0])]), Top((Paint, Rectangle(0, 1, 4, 2))))!;
        var combination = prepared.Model!.Combinations[0];
        prepared = prepared with { Model = prepared.Model with { Combinations = [combination with { Paint = [combination.Paint[0] with { Runs = [2] }] }] } };

        Assert.Equal([Unknown], FamilyTypeProgramTests.AssertSame(prepared, Type()));
    }

    // A line that ends short of the border parts nothing, and one whose ends change places has its sides changed.
    [SkippableFact]
    public void ALineThatEndsShortOrTurnsBackIsRefusedAsInCSharp()
    {
        var model = Frame(false, [(Paint, [0])]);
        // The far end stands at a place of its own, which the saved state has at the border.
        var combination = model.Combinations[0];
        var free = combination.Paint[0].Lines[0];
        var variables = model.Variables.ToArray();
        variables[11] = new(4, false);
        model = model with
        {
            Variables = variables,
            Combinations = [combination with { Paint = [combination.Paint[0] with { Lines = [free with { End = free.End with { X = 11 } }] }] }],
        };
        var prepared = Told(model, Top((Paint, Rectangle(0, 1, 4, 2))))!;

        AssertPainted(prepared, Type(cross: 4), (Paint, 4));
        // Past the border it parts the face all the same.
        AssertPainted(prepared, Type(cross: 5), (Paint, 4));
        Assert.Equal(["", "", Unknown], FamilyTypeProgramTests.AssertSame(prepared, Type(cross: 4), Type(cross: 5), Type(cross: 3)));

        // The near end goes past the far border and the far end past the near one.
        prepared = Told(model with
        {
            Variables = [.. variables, new(0, false)],
            Equations = [.. model.Equations.Select(equation => equation.ParameterId == Cross ? equation with { Sign = -1 } : equation), new([new(12, 1)], Near, 1, 0, 90)],
            Combinations = [combination with { Paint = [combination.Paint[0] with { Lines = [free with { Start = free.Start with { X = 12 }, End = free.End with { X = 11 } }] }] }],
        }, Top((Paint, Rectangle(0, 1, 4, 2))))!;
        Assert.Equal([Unknown], FamilyTypeProgramTests.AssertSame(prepared, [.. Type(cross: 1), (Near, 5)]));
    }

    // The second line parts the piece below the first: a piece of a piece, with a paint of its own beside that of the first line.
    [SkippableFact]
    public void APieceOfAPieceFollowsBothLinesAsInCSharp()
    {
        var prepared = Told(Frame(true, [(Paint, [1, 0]), (OtherPaint, [0])]),
            Top((Paint, Rectangle(0, 0, 3, 1)), (OtherPaint, Rectangle(0, 1, 4, 2)), (7, Rectangle(3, 0, 4, 1))))!;

        AssertPainted(prepared, Type(), (Paint, 3), (OtherPaint, 4));
        AssertPainted(prepared, Type(width: 6, cut: 0.5, cross: 1.5), (Paint, 0.75), (OtherPaint, 9));
        Assert.Equal(["", "", Unknown], FamilyTypeProgramTests.AssertSame(prepared, Type(), Type(width: 6, cut: 0.5, cross: 1.5), Type(cross: 4.5)));
    }

    [Fact]
    public void ThePaintedPiecesAreThoseTheFileStores()
    {
        FamilyModel One() => Frame(false, [(Paint, [0])]);
        var above = Rectangle(0, 1, 4, 2);

        Assert.NotNull(Told(One(), Top((Paint, above))));
        // The outline may have more corners.
        Assert.NotNull(Told(One(), Top((Paint, [[0, 1, 1], [2, 1, 1], [4, 1, 1], [4, 2, 1], [0, 2, 1]]))));
        // A splitter no mark names parts the rest of the face into regions that look as it does.
        Assert.NotNull(Told(One(), Top((Paint, above), (7, Rectangle(0, 0, 2, 1)), (7, Rectangle(2, 0, 4, 1)))));
        Assert.Null(Told(One(), Top((Paint, above), (OtherPaint, Rectangle(0, 0, 2, 1)))));
        // No region, one of another material, one whose border is elsewhere, and one along a face turned away.
        Assert.Null(Told(One(), Top()));
        Assert.Null(Told(One(), Top((OtherPaint, above))));
        Assert.Null(Told(One(), Top((Paint, Rectangle(0, 1.01, 4, 2)))));
        Assert.Null(Told(One(), Top((Paint, above)), new GeoFace([0, 0, 1], [0, 0, -1])
        {
            OuterVertices = Rectangle(0, 0, 4, 2), SurfaceRegions = [new(Paint, above, [])],
        }));
        // A second region looks unlike its face and no mark names it; another mark has no region of its own.
        Assert.Null(Told(One(), Top((Paint, above), (OtherPaint, Rectangle(0, 0, 4, 1)))));
        Assert.Null(Told(Frame(false, [(Paint, [0]), (Paint, [0])]), Top((Paint, above))));
        Assert.NotNull(Told(Frame(false, [(Paint, [0]), (Paint, [0])]), Top((Paint, above), (Paint, Rectangle(0, 0, 4, 1)))));
        // A region in a plane without marks.
        Assert.Null(Told(One(), Top((Paint, above)), new GeoFace([0, 0, 2], [0, 0, 1])
        {
            OuterVertices = [[1, 2, 2], [2, 2, 2], [2, 3, 2], [1, 3, 2]], SurfaceRegions = [new(Paint, [[1, 2, 2], [2, 2, 2], [2, 3, 2]], [])], NestedRenderStyleId = 7,
        }));
        // The piece lies along a line the mark does not name.
        Assert.Null(Told(Frame(true, [(Paint, [1]), (OtherPaint, [0])]), Top((Paint, Rectangle(0, 0, 3, 1)), (OtherPaint, above))));
        // The style of the paint does not give a face its material.
        Assert.Null(Told(Frame(false, [(5, [0])]), Top((5, above))));
    }

    [SkippableTheory]
    [InlineData(-0.5, false)]
    [InlineData(0, false)]
    [InlineData(0.5, true)]
    public void AnUnmatchedPaintMayTouchButMustNotOverlapTheSavedFace(double end, bool overlaps)
    {
        var model = Frame(false, [(Paint, [0])], cut: 4);
        FamilyVariable[] variables = [.. model.Variables];
        variables[1] = new(5, false);
        var combination = Assert.Single(model.Combinations);
        var paint = Assert.Single(combination.Paint);
        model = model with { Variables = variables, Combinations = [combination with
        {
            Paint = [paint with { Lines = [new(new(10, 2, 4), new(10, 3, 4), 1, 1)] }],
        }] };
        var top = Top((Paint, Rectangle(0, 0, 4, 2)), (7, Rectangle(4, 0, 5, 2)), (OtherPaint, Rectangle(-10, 0, end, 2)));
        top.OuterVertices = Rectangle(0, 0, 5, 2);
        Assert.Equal(overlaps, FamilyCombine.InRegions([top], FamilyTypeProgramTests.MaterialOf) == null);

        var prepared = Told(model, top);
        if (overlaps) Assert.Null(prepared);
        else
        {
            Assert.NotNull(prepared);
            AssertPainted(prepared, Type(width: 5, cut: 4), (Paint, 8));
            Assert.Equal([""], FamilyTypeProgramTests.AssertSame(prepared, Type(width: 5, cut: 4)));
        }
    }

    [Fact]
    public void ConflictingMaterialsForOneSavedPieceAreRefusedInEitherOrder()
    {
        var model = Frame(false, [(Paint, [0])]);
        var above = Rectangle(0, 1, 4, 2);

        Assert.Null(Told(model, Top((7, above), (Paint, above))));
        Assert.Null(Told(model, Top((Paint, above), (7, above))));
        Assert.NotNull(Told(model, Top((Paint, above), (Paint, above))));
    }

    // A relation leaves the line a place: the type is refused, as a form with one is.
    [SkippableFact]
    public void ALineNothingPlacesIsRefusedAsInCSharp()
    {
        var prepared = Told(Frame(false, [(Paint, [0])]), Top((Paint, Rectangle(0, 1, 4, 2))))!;
        prepared = prepared with { Model = prepared.Model! with { Equations = [.. prepared.Model.Equations.Where(equation => equation.ParameterId != Cut)] } };

        Assert.Equal(["underdetermined"], FamilyTypeProgramTests.AssertSame(prepared, Type()));
    }

    // The shape the file stores is drawn with the regions of its faces, where those make up the face.
    [Fact]
    public void AStoredFaceIsDrawnAsItsRegions()
    {
        int Styled(GeoFace face) => FamilyTypeProgramTests.MaterialOf(face);
        var above = Rectangle(0, 1, 4, 2);
        var below = Rectangle(0, 0, 4, 1);
        // The face of another outline has regions that are not of this one.
        var painted = Top((Paint, above), (7, below), (Paint, Rectangle(10, 0, 12, 2)));

        var faces = FamilyCombine.InRegions([painted], Styled)!;

        Assert.Equal([(Paint, 4.0), (7, 4.0)], faces.Select(face => (Styled(face), Area(face))));
        Assert.All(faces, face => Assert.Null(face.SurfaceRegions));
        Assert.Null(FamilyCombine.InRegions([Top((Paint, above))], Styled));
        // Regions of the material of their face change nothing.
        var plain = Top((7, above));
        Assert.Same(plain, Assert.Single(FamilyCombine.InRegions([plain], Styled)!));

        static double Area(GeoFace face) => (face.OuterVertices!.Max(point => point[0]) - face.OuterVertices!.Min(point => point[0]))
            * (face.OuterVertices!.Max(point => point[1]) - face.OuterVertices!.Min(point => point[1]));
    }
}
