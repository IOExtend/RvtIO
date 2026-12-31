using System.Reflection;
using RvtIO.Families;
using RvtIO.Meshes;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

// A loaded family that holds instances of its own (FamilyNested.Inner): a frame whose one instance inside is a revolved cylinder.
// Both are placed by hand here: the host stands the frame, the frame stands the cylinder at a point of its own.
public partial class FamilyTypeProgramTests
{
    private const int InnerSymbol = 71, Inside = 90, OfFrameRadius = 565, OfFrameHeight = 566;
    private const long FrameRadius = 700, FrameHeight = 701, FrameShown = 702, InnerShown = 703;

    // The host places the frame; the frame places the cylinder at (0.5, 0, 1) of its own, turned by <innerBasis>. The numbers of the
    // host give the frame its radius and height, and the frame gives them to the cylinder, which is shown by the frame's own number.
    private static (FamilyPreparation Prepared, FamilyRecords Host) Framed(double[][] outerBasis, double[][]? innerBasis = null,
        bool innerShownByParameter = false)
    {
        var cylinder = Model(SyntheticRevolution.Cylinder());
        var cylinderRows = new Dictionary<long, FamilyFormulas.Row>
        {
            [SyntheticSweep.Width] = new(SyntheticSweep.Width, StorageType.Double, null, false, new(1)),
            [SyntheticSweep.Height] = new(SyntheticSweep.Height, StorageType.Double, null, false, new(2)),
        };
        var cylinderShape = new NestedShape
        {
            Link = new(998, 1, 6, new Dictionary<long, long>
            {
                [OfFrameRadius] = SyntheticSweep.Width, [OfFrameHeight] = SyntheticSweep.Height,
            }),
            Model = cylinder, Formulas = new FamilyFormulas(null!, null!, cylinderRows, []),
            TypeValues = new Dictionary<long, double> { [SyntheticSweep.Width] = 1, [SyntheticSweep.Height] = 2 },
        };
        var inner = new FamilyPlacement(Inside, InnerSymbol, InnerSymbol, [0, 1, 2], innerBasis ?? Identity,
            innerShownByParameter ? FrameShown : null);
        var frame = new FamilyModel([new(0.5, true), new(0, true), new(1, true)], [], []) { Placements = [inner] };
        var frameRecords = SyntheticFamily.Leaf() with
        {
            Associations = [new(Inside, OfFrameRadius, FrameRadius), new(Inside, OfFrameHeight, FrameHeight)],
            Symbols = [new FamilySymbolRecord(InnerSymbol, 998, [], new Dictionary<int, FamilyLocalPlane>())],
        };
        var savedFrame = new Dictionary<long, double> { [FrameRadius] = 1, [FrameHeight] = 2, [FrameShown] = 1 };
        var (found, refusal) = FamilyNested.Solve(cylinderShape, inner, frameRecords, savedFrame, [0.5, 0, 1]);
        Assert.True(found != null, refusal?.ToString());
        var stored = FamilyNested.Faces(found, inner).DistinctBy(face => (face.ElementId, face.Key))
            .ToDictionary(face => (face.ElementId, face.Key), face => new GeoFace([0, 0, 0], [0, 0, 1]) { RenderStyleId = 7 });
        var innerState = new NestedPlacementState(cylinderShape, stored) { Given = FamilyNested.GivenByHost(cylinderShape, inner, frameRecords) };
        var frameRows = new Dictionary<long, FamilyFormulas.Row>
        {
            [FrameRadius] = new(FrameRadius, StorageType.Double, null, false, new(1)),
            [FrameHeight] = new(FrameHeight, StorageType.Double, null, false, new(2)),
            [FrameShown] = new(FrameShown, StorageType.Integer, null, false, new(1)),
        };
        var preparedFrame = new FamilyPreparation(frame, new Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace>(), [], null)
        {
            Nested = new Dictionary<int, NestedPlacementState> { [Inside] = innerState },
        };
        var frameShape = new NestedShape
        {
            Link = new(999, 1, 5, new Dictionary<long, long>
            {
                [OfTheInstanceRadius] = FrameRadius, [OfTheInstanceHeight] = FrameHeight, [OfTheInstanceShown] = FrameShown,
            }),
            Model = frame, Formulas = new FamilyFormulas(null!, null!, frameRows, []), TypeValues = savedFrame,
            Inner = new NestedInner(preparedFrame, frameRecords),
        };
        var host = SyntheticFamily.Leaf() with
        {
            Associations =
            [
                new(Standing, OfTheInstanceRadius, HostRadius), new(Standing, OfTheInstanceHeight, HostHeight),
                new(Standing, OfTheInstanceShown, HostShown),
            ],
            Symbols = [new FamilySymbolRecord(NestedSymbol, 999, [], new Dictionary<int, FamilyLocalPlane>())],
        };
        var placement = new FamilyPlacement(Standing, NestedSymbol, NestedSymbol, [0, 1, 2], outerBasis, null);
        var model = new FamilyModel([new(1.5, true), new(0.25, true), new(2, true)], [], []) { Placements = [placement] };
        var state = new NestedPlacementState(frameShape, new Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace>())
        {
            Given = FamilyNested.GivenByHost(frameShape, placement, host),
        };
        return (new FamilyPreparation(model, new Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace>(), [Standing], null)
        {
            Nested = new Dictionary<int, NestedPlacementState> { [Standing] = state },
        }, host);
    }

    // Laid on its side: the axis of the cylinder runs along -y.
    private static double[][] Quarter => [[1, 0, 0], [0, 0, 1], [0, -1, 0]];

    private static double[][] Mirror => [[-1, 0, 0], [0, 1, 0], [0, 0, 1]];

    // The cylinder inside the frame stands where the frame puts it and the host puts the frame: the box of the computed shape is the
    // box of the cylinder moved by both.
    [SkippableTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void AnInstanceInsideALoadedFamilyIsComputedAsInCSharp(bool mirrored, bool turnedInside)
    {
        var (prepared, host) = Framed(mirrored ? Mirror : Identity, turnedInside ? Quarter : null);

        var codes = AssertSameNested(prepared, host, [(HostRadius, 1), (HostHeight, 2), (HostShown, 1)],
            [(HostRadius, 1.4), (HostHeight, 2), (HostShown, 1)], [(HostRadius, 0.8), (HostHeight, 3), (HostShown, 1)]);

        Assert.Equal(["", "", ""], codes);
        var bounds = Bounds(ElementMeshes.ComputeShape(prepared, host,
            new Dictionary<long, double> { [HostRadius] = 1.4, [HostHeight] = 2, [HostShown] = 1 }, MaterialOf, ElementMeshes.SmoothFacets));
        // The cylinder's centre is (0.5, 0, 1) in the frame; the frame stands at (1.5, 0.25, 2) of the host, mirrored along x or not.
        double x = 1.5 + (mirrored ? -1 : 1) * 0.5;
        Assert.Equal(x - 1.4, bounds[0], 3);
        Assert.Equal(x + 1.4, bounds[1], 3);
        if (turnedInside)
        {
            Assert.Equal(0.25 - 2, bounds[2], 9);
            Assert.Equal(0.25, bounds[3], 9);
            Assert.Equal(3 - 1.4, bounds[4], 3);
            Assert.Equal(3 + 1.4, bounds[5], 3);
        }
        else
        {
            Assert.Equal(0.25 - 1.4, bounds[2], 3);
            Assert.Equal(0.25 + 1.4, bounds[3], 3);
            Assert.Equal(2 + 1, bounds[4], 9);
            Assert.Equal(2 + 1 + 2, bounds[5], 9);
        }
    }

    [Fact]
    public void TwoStretchedInstancesInsideALoadedFamilyRecalculateTheirHeldOffsets()
    {
        var (prepared, host) = Framed(Identity);
        var frame = prepared.Nested![Standing].Shape;
        var inside = frame.Inner!;
        var cylinder = inside.Prepared.Nested![Inside];
        var first = frame.Model.Placements.Single() with { Flex = new(SyntheticSweep.Height, 3) };
        var second = first with { ElementId = Inside + 1, Flex = new(SyntheticSweep.Height, 4) };
        var records = inside.Records with
        {
            Associations = [.. inside.Records.Associations, .. inside.Records.Associations.Select(association =>
                association with { ElementId = second.ElementId })],
        };
        var source = Stretchable().Calc.Sources.Single();
        FamilyHeldPlaces.HeldCalc Hold(FamilyPlacement placement, long id) => new(
            new FamilyHeldPlane(placement.ElementId, [FrameHeight], "top") { Offsets = [new(0, 2, 2, 0)] },
            placement, cylinder.Shape, [source], [id], [source.Variable!.Value]);
        var model = frame.Model with
        {
            Variables = [.. frame.Model.Variables, new(0, false), new(0, false)],
            // The difference from the saved 2-foot top is the stretch of each cylinder.
            Equations = [new([new(3, 1), new(2, 2)], 800, 1, 0, Inside, IsOffset: true),
                new([new(4, 1), new(2, 2)], 801, 1, 0, second.ElementId, IsOffset: true)],
            Placements = [first, second],
        };
        var loaded = inside.Prepared with
        {
            Model = model,
            Nested = new Dictionary<int, NestedPlacementState> { [Inside] = cylinder, [second.ElementId] = cylinder },
            HeldCalcs = [Hold(first, 800), Hold(second, 801)],
        };
        frame = new NestedShape
        {
            Link = frame.Link, Model = model, Formulas = frame.Formulas, TypeValues = frame.TypeValues, Inner = new(loaded, records),
        };
        var placement = prepared.Model!.Placements.Single();
        var values = new Dictionary<long, double> { [HostRadius] = 1, [HostHeight] = 2, [HostShown] = 1 };
        var stored = new double[] { 1.5, 0.25, 2 };

        var (saved, savedRefusal) = FamilyNested.Solve(frame, placement, host, values, stored);
        Assert.Null(savedRefusal);
        Assert.Equal(2, saved!.Inner.Count);
        values[HostHeight] = 3;
        var (changed, refusal) = FamilyNested.Solve(frame, placement, host, values, stored);

        Assert.Null(refusal);
        Assert.Equal(3, changed!.Values[800], 9);
        Assert.Equal(3, changed.Values[801], 9);
        Assert.Equal(2, changed.Inner.Count);
        Assert.All(changed.Inner, item => Assert.Equal(4, item.Solution.Values[SyntheticSweep.Height], 9));
    }

    // A plate that an array of cutters cuts, loaded into the host, which gives the array its count: a count the file stores no
    // members for is refused as it is for the array of a family document, in C# and on the page.
    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACountOfAnArrayInsideALoadedFamilyIsTakenOrRefusedAsInCSharp(bool lastHeld)
    {
        const int sizeOfPlate = 565, countOfPlate = 566;
        const long hostSize = 300, hostCount = 301;
        var document = CutterWorld.Document(new CutterOptions { Xs = [-1.2, -0.6, 0], Size = 0.4, LastHeld = lastHeld }, CutterWorld.Type(0.4));
        Assert.Null(ElementMeshes.ComputeFamilyType(document, 0).Refusal);
        var family = document.RawData.Family!;
        var own = ElementMeshes.ValuesOf(family.Types!.Types[0]);
        var shape = new NestedShape
        {
            Link = new(998, 1, 6, new Dictionary<long, long> { [sizeOfPlate] = CutterWorld.Size, [countOfPlate] = CutterWorld.Count }),
            Model = family.Prepared!.Model!, TypeValues = own, Inner = new(family.Prepared, family.Records!),
            Formulas = new FamilyFormulas(null!, null!, new[] { CutterWorld.Width, CutterWorld.Height, CutterWorld.Size, CutterWorld.Count }
                .ToDictionary(id => id, id => new FamilyFormulas.Row(id, StorageType.Double, null, false, new(own[id]))), []),
        };
        var host = SyntheticFamily.Leaf() with
        {
            Associations = [new(Standing, sizeOfPlate, hostSize), new(Standing, countOfPlate, hostCount)],
            Symbols = [new FamilySymbolRecord(NestedSymbol, 998, [], new Dictionary<int, FamilyLocalPlane>())],
        };
        var placement = new FamilyPlacement(Standing, NestedSymbol, NestedSymbol, [0, 1, 2], Identity, null);
        var (solution, refusal) = FamilyNested.Solve(shape, placement, host,
            new Dictionary<long, double> { [hostSize] = 0.4, [hostCount] = 3 }, [1.5, 0.25, 2]);
        Assert.True(solution != null, refusal?.ToString());
        var stored = FamilyNested.Faces(solution, placement).DistinctBy(face => (face.ElementId, face.Key))
            .ToDictionary(face => (face.ElementId, face.Key), _ => new GeoFace([0, 0, 0], [0, 0, 1]) { RenderStyleId = 7 });
        var prepared = new FamilyPreparation(
            new FamilyModel([new(1.5, true), new(0.25, true), new(2, true)], [], []) { Placements = [placement] },
            new Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace>(), [Standing], null)
        {
            Nested = new Dictionary<int, NestedPlacementState>
            {
                [Standing] = new(shape, stored) { Given = FamilyNested.GivenByHost(shape, placement, host) },
            },
        };
        double[] counts = [3, 2, 5, 0, 1, 2.5];

        var codes = AssertSameNested(prepared, host, [.. counts.Select(count => new[] { (hostSize, 0.4), (hostCount, count) })]);

        string beyond = lastHeld ? "unsupported-construct" : "";
        Assert.Equal(["", beyond, beyond, .. Enumerable.Repeat("unsupported-construct", 3)], codes);
        for (int i = 0; i < counts.Length; i++)
        {
            var computed = ElementMeshes.ComputeShape(prepared, host, new Dictionary<long, double> { [hostSize] = 0.4, [hostCount] = counts[i] },
                MaterialOf, ElementMeshes.SmoothFacets);
            if (codes[i] == "") Assert.Equal(6 - counts[i] * 0.45, ClosedSolid.Volume(Assert.Single(computed.Elements!).Meshes), 9);
            else Assert.Equal($"count of array {CutterWorld.ArrayId}", computed.Refusal?.Detail);
        }
    }

    private static T Private<T>(string name, params object?[] arguments) => (T)typeof(ElementMeshes).GetMethod(name,
        BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, arguments)!;

    // What the host stores for a frame at the saved type is the cut of the cylinder inside it, drawn as one shape: the frame is computed
    // only where the shape it draws is that one. The faces are those of the file (cut as the file cuts a circle), and the same shape moved,
    // enlarged or without its top is not the stored one.
    [SkippableTheory]
    [InlineData("same", true)]
    [InlineData("moved", false)]
    [InlineData("narrower", false)]
    [InlineData("shorter", false)]
    [InlineData("none", false)]
    public void AFrameIsComputedOnlyWhereTheShapeItDrawsIsTheStoredOne(string stored, bool computed)
    {
        var (prepared, host) = Framed(Identity);
        var state = prepared.Nested![Standing];
        var placement = prepared.Model!.Placements.Single();
        var saved = new Dictionary<long, double> { [HostRadius] = 1, [HostHeight] = 2, [HostShown] = 1 };
        var (solution, refusal) = FamilyNested.Solve(state.Shape, placement, host, saved, [1.5, 0.25, 2]);
        Assert.True(solution != null, refusal?.ToString());
        Func<GeoFace, int> material = MaterialOf;
        var own = new NestedPlacementState(state.Shape, new Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace>());
        var file = Private<List<GeoFace>>("DrawnInstance", own, solution, placement, material, 0);
        // The file marks the sides of a round as curved.
        foreach (var face in file.Where(face => Math.Abs(face.Normal[2]) < 0.5)) face.CurvedSurface = true;
        IReadOnlyList<GeoFace>? held = stored switch
        {
            "moved" => [.. file.Select(face => Shifted(face, 0.01, 0))],
            "narrower" => [.. file.Select(face => Shifted(face, 0, 0.02))],
            "shorter" => [.. file.Where(face => face.Normal[2] < 0.5)],
            "none" => null,
            _ => file,
        };

        var found = Private<NestedPlacementState?>("ComputedInner", state.Shape, solution, placement, state.Given, held, material);

        Assert.Equal(computed, found != null);
    }

    // The face moved along x, or its sides pulled in towards the axis of the cylinder.
    private static GeoFace Shifted(GeoFace face, double along, double inwards)
    {
        double[] Move(double[] point)
        {
            double x = point[0] - 3.5, y = point[1] - 0.25;
            double scale = inwards > 0 && Math.Abs(face.Normal[2]) < 0.5 ? 1 - inwards / Math.Max(Math.Sqrt(x * x + y * y), 1e-9) : 1;
            return [3.5 + x * scale + along, 0.25 + y * scale, point[2]];
        }
        return new GeoFace(Move(face.Origin), face.Normal)
        {
            OuterVertices = face.OuterVertices!.ConvertAll(Move), InnerVertices = face.InnerVertices?.ConvertAll(ring => ring.ConvertAll(Move)),
            CurvedSurface = face.CurvedSurface, RenderStyleId = face.RenderStyleId,
        };
    }

    // What the frame shows of the cylinder follows the number the type gives it, in C# and on the page.
    [SkippableFact]
    public void AnInstanceInsideALoadedFamilyThatATypeHidesIsComputedAsInCSharp()
    {
        var (prepared, host) = Framed(Identity, innerShownByParameter: true);

        var codes = AssertSameNested(prepared, host, [(HostRadius, 1), (HostHeight, 2), (HostShown, 1)],
            [(HostRadius, 1), (HostHeight, 2), (HostShown, 0)]);

        Assert.Equal(["", ""], codes);
        var hidden = ElementMeshes.ComputeShape(prepared, host,
            new Dictionary<long, double> { [HostRadius] = 1, [HostHeight] = 2, [HostShown] = 0 }, MaterialOf, ElementMeshes.SmoothFacets);
        Assert.Empty(Assert.Single(hidden.Elements!).Meshes);
    }

    // An instance inside that is not computed is drawn as the frame's document stores it, moved to where the positions of the frame
    // put it, with the material the frame's own parameter gives it, if one does; no number of the frame is asked of it.
    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnInstanceInsideALoadedFamilyTakenFromItsDocumentIsDrawnAsInCSharp(bool finished)
    {
        const long Finish = 704;
        var (prepared, host) = Framed(Identity, innerShownByParameter: true);
        var frame = prepared.Nested![Standing].Shape;
        var inside = frame.Inner!;
        var inner = inside.Prepared.Model!.Placements.Single();
        var (found, refusal) = FamilyNested.Solve(inside.Prepared.Nested![Inside].Shape, inner, inside.Records,
            new Dictionary<long, double>(frame.TypeValues) { [Finish] = 7 }, [0.5, 0, 1]);
        Assert.True(found != null, refusal?.ToString());
        var faces = FamilyNested.Faces(found, inner).Select(face => face.Face).ToList();
        // A material no other face has, so that the page knows it from this one only.
        foreach (var face in faces) face.RenderStyleId = 8;
        var carried = new CarriedInstance(faces, new Dictionary<long, double?>(), new("unsupported-construct", "taken"))
        {
            Material = finished ? Finish : null,
        };
        // The frame's radius lifts the point the instance stands at.
        var model = new FamilyModel([new(0.5, true), new(0, true), new(1, false), new(0, true)],
            [new([new(2, 1), new(3, -1)], FrameRadius, 1, 0, 12)], []) { Placements = [inner] };
        var shape = new NestedShape
        {
            Link = frame.Link, Model = model,
            Formulas = new FamilyFormulas(null!, null!, new Dictionary<long, FamilyFormulas.Row>
            {
                [FrameRadius] = new(FrameRadius, StorageType.Double, null, false, new(1)),
                [FrameShown] = new(FrameShown, StorageType.Integer, null, false, new(1)),
                [Finish] = new(Finish, StorageType.ElementId, null, false, new(9)),
            }, []),
            TypeValues = new Dictionary<long, double>(frame.TypeValues) { [Finish] = 9 },
            Inner = new NestedInner(inside.Prepared with
            {
                Model = model, Nested = null, Carried = new Dictionary<int, CarriedInstance> { [Inside] = carried },
            }, inside.Records),
        };
        prepared = prepared with { Nested = new Dictionary<int, NestedPlacementState> { [Standing] = prepared.Nested[Standing] with { Shape = shape } } };

        var codes = AssertSameNested(prepared, host, [(HostRadius, 1), (HostHeight, 2), (HostShown, 1)],
            [(HostRadius, 1.4), (HostHeight, 2), (HostShown, 1)], [(HostRadius, 1.4), (HostHeight, 2), (HostShown, 0)]);

        Assert.Equal(["", "", ""], codes);
        var computed = ElementMeshes.ComputeShape(prepared, host,
            new Dictionary<long, double> { [HostRadius] = 1.4, [HostHeight] = 2, [HostShown] = 1 }, MaterialOf, ElementMeshes.SmoothFacets);
        var bounds = Bounds(computed);
        Assert.Equal(2 + 1.4, bounds[4], 9);
        Assert.Equal(2 + 1.4 + 2, bounds[5], 9);
        int material = finished ? 9 : 8;
        Assert.Equal(material, Assert.Single(computed.Elements!.SelectMany(element => element.Meshes).Select(mesh => mesh.MaterialId).Distinct()));
        var (data, _) = FamilyTypeProgram.Describe(prepared, host,
            [new Dictionary<long, double> { [HostRadius] = 1, [HostHeight] = 2, [HostShown] = 1 }], MaterialOf, IsMaterial, Scale,
            ElementMeshes.SmoothFacets);
        Assert.Contains(material, System.Text.Json.Nodes.JsonNode.Parse(data)!["materials"]!.AsArray().Select(id => (int)id!));
    }

    // A number the type does not give is refused as C# refuses it: by the host, for the frame, or by the frame, for the cylinder.
    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnInstanceInsideALoadedFamilyThatATypeGivesNoNumberIsRefusedAsInCSharp(bool hideAll)
    {
        var (prepared, host) = Framed(Identity);

        var codes = AssertSameNested(prepared, host, [(HostRadius, 1), (HostShown, 1)], [(HostHeight, 2), (HostShown, 1)],
            hideAll ? [(HostRadius, 1), (HostHeight, 2)] : [(HostRadius, 1), (HostHeight, 2), (HostShown, 1)]);

        Assert.Equal("underdetermined", codes[0]);
        Assert.Equal("underdetermined", codes[1]);
    }

    // An instance inside whose symbol the frame does not hold is no instance the frame can solve: it refuses, on the page as in C#.
    [SkippableFact]
    public void AnInstanceInsideALoadedFamilyWhoseSymbolIsUnknownIsRefusedAsInCSharp()
    {
        var (prepared, host) = Framed(Identity);
        var frame = prepared.Nested![Standing].Shape;
        var broken = frame.Inner!.Records with { Symbols = [new FamilySymbolRecord(InnerSymbol, 12345, [], new Dictionary<int, FamilyLocalPlane>())] };
        var shape = new NestedShape
        {
            Link = frame.Link, Model = frame.Model, Formulas = frame.Formulas, TypeValues = frame.TypeValues,
            Inner = new NestedInner(frame.Inner.Prepared, broken),
        };
        prepared = prepared with { Nested = new Dictionary<int, NestedPlacementState> { [Standing] = prepared.Nested[Standing] with { Shape = shape } } };

        var codes = AssertSameNested(prepared, host, [(HostRadius, 1), (HostHeight, 2), (HostShown, 1)]);

        Assert.Equal(["unsupported-construct"], codes);
    }

    // An instance inside that no stored face names the style of is no shape: refused as degenerate, as in C#.
    [SkippableFact]
    public void AnInstanceInsideALoadedFamilyWithoutAStoredFaceIsRefusedAsInCSharp()
    {
        var (prepared, host) = Framed(Identity);
        var frame = prepared.Nested![Standing].Shape;
        var inner = frame.Inner!.Prepared.Nested![Inside];
        var bare = frame.Inner.Prepared with { Nested = new Dictionary<int, NestedPlacementState> { [Inside] = inner with
            {
                Stored = new Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace>(),
            } } };
        var shape = new NestedShape
        {
            Link = frame.Link, Model = frame.Model, Formulas = frame.Formulas, TypeValues = frame.TypeValues,
            Inner = new NestedInner(bare, frame.Inner.Records),
        };
        prepared = prepared with { Nested = new Dictionary<int, NestedPlacementState> { [Standing] = prepared.Nested[Standing] with { Shape = shape } } };

        var codes = AssertSameNested(prepared, host, [(HostRadius, 1), (HostHeight, 2), (HostShown, 1)]);

        Assert.Equal(["degenerate-geometry"], codes);
    }
}

public class FamilyNestedInnerRefusalTests
{
    private static readonly double[][] Basis = [[1, 0, 0], [0, 1, 0], [0, 0, 1]];

    private static NestedShape Shape(FamilyModel? model = null) => new()
    {
        Link = new(999, 1, 5, new Dictionary<long, long>()),
        Model = model ?? new FamilyModel([], [], []),
        Formulas = new FamilyFormulas(null!, null!, new Dictionary<long, FamilyFormulas.Row>(), []),
        TypeValues = new Dictionary<long, double>(),
    };

    private static NestedPlacementState State(NestedShape shape, params long[] given) =>
        new(shape, new Dictionary<(int, FamilyFaceKey), GeoFace>()) { Given = given.ToHashSet() };

    private static FamilyExtrusion Form(long? material) =>
        new(50, [[new(0, 1, 2), new(0, 1, 2), new(0, 1, 2)]], 2, 0, 0, new Dictionary<FamilyFaceKey, int>(), null, null)
        {
            MaterialParameterId = material,
        };

    private static (NestedShape? Shape, RvtFamilyRefusal? Refusal) Prepare(FamilyModel model, Func<GeoFace, int>? materialOf = null,
        FamilyData? data = null)
    {
        var nested = new NestedFamilyData(new LoadedFamily(999, 1, 5, new Dictionary<long, long>()),
            data ?? new FamilyData { Elements = [], Nested = [] },
            new FamilyFormulas(null!, null!, new Dictionary<long, FamilyFormulas.Row>(), []));
        return FamilyNested.PrepareInstances(nested, new RevitFileInfo(), materialOf ?? (_ => 0), model, SyntheticFamily.Leaf(),
            new RvtFamilyTypes(0, [new("T", [])]));
    }

    private static FamilyModel WithInstance(Func<FamilyPlacement, FamilyPlacement>? change = null) =>
        new FamilyModel([new(0, true)], [], []) { Placements = [(change ?? (placement => placement))(new(70, 1, 1, [0, 0, 0], Basis, null))] };

    // A loaded family that holds instances is read down one level; whatever it holds besides is refused as before: it has instances of
    // its own. The one case that is not refused here goes on to the records of the loaded family, which the test has none of.
    [Fact]
    public void ALoadedFamilyOfInstancesAloneIsReadOnToItsRecords()
    {
        var (shape, refusal) = Prepare(WithInstance());

        Assert.Null(shape);
        Assert.DoesNotContain("instances of its own", refusal!.Detail);
    }

    public static TheoryData<string> Refused() => new()
    {
        "no way to tell a material", "depth", "stand-in", "combination", "array", "turn", "cut form",
        "profile formula",
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public void ALoadedFamilyThatHoldsMoreThanInstancesIsRefusedAsHavingInstancesOfItsOwn(string what)
    {
        var model = what switch
        {
            "combination" => WithInstance() with { Combinations = [new(60, [50, 51])] },
            "array" => WithInstance(placement => placement with { Array = new FamilyArrayPlace(1, 5, 0, 1, false) }),
            "turn" => WithInstance(placement => placement with { Turn = new FamilyStandTurn(50, null, 0, null, 0, false, 0, 1, 1) }),
            "cut form" => WithInstance() with { CutForms = new Dictionary<int, IReadOnlyList<int>> { [50] = [70] } },
            "profile formula" => WithInstance() with { ProfileFormulas = [new FamilyProfileFormulas(50, null!, new Dictionary<long, long>(), new Dictionary<long, double>(), new Dictionary<long, long>(), "")] },
            _ => WithInstance(),
        };
        var data = what == "depth" ? new FamilyData { Elements = [] } : new FamilyData { Elements = [], Nested = [], HostStandIn = what == "stand-in" ? 50 : null };

        var (shape, refusal) = Prepare(model, what == "no way to tell a material" ? null : _ => 0, data);
        if (what == "no way to tell a material") (shape, refusal) = FamilyNested.PrepareInstances(
            new NestedFamilyData(new LoadedFamily(999, 1, 5, new Dictionary<long, long>()), data, null!), new RevitFileInfo(), null, model,
            SyntheticFamily.Leaf(), new RvtFamilyTypes(0, [new("T", [])]));

        Assert.Null(shape);
        Assert.Equal("unsupported-construct", refusal!.Code);
        Assert.Contains("instances of its own", refusal.Detail);
    }

    // Forms beside the instances are drawn with them: the gate no longer refuses them, and they go on to the records of the loaded family.
    [Theory]
    [InlineData("extrusion")]
    [InlineData("revolution")]
    public void FormsBesideTheInstancesOfALoadedFamilyAreReadOnToItsRecords(string what)
    {
        var model = what switch
        {
            "extrusion" => WithInstance() with { Extrusions = [Form(null)] },
            _ => WithInstance() with { Revolutions = [FamilyRevolutionOf()] },
        };

        var (shape, refusal) = Prepare(model);

        Assert.Null(shape);
        Assert.DoesNotContain("instances of its own", refusal!.Detail);
    }

    // The form a family is placed on a face by is left out of what an instance draws: only a plain extrusion is, as every other
    // kind of form (and one joined to a solid) would be drawn all the same.
    [Fact]
    public void OnlyAPlainExtrusionCanStandForTheFaceOfAnInstance()
    {
        var extruded = new FamilyModel([], [], []) { Extrusions = [Form(null)] };
        var revolved = new FamilyModel([], [], []) { Revolutions = [FamilyRevolutionOf()] };
        var swept = new FamilyModel([], [], []) { Sweeps = FamilyModelBuilder.Build(SyntheticSweep.Pi()).Model!.Sweeps };
        var joined = extruded with { Combinations = [new(60, [50, 51])] };

        Assert.True(FamilyNested.CanLeaveOut(extruded, 50));
        Assert.True(FamilyNested.CanLeaveOut(joined, 49));
        Assert.False(FamilyNested.CanLeaveOut(joined, 50));
        Assert.False(FamilyNested.CanLeaveOut(revolved, revolved.Revolutions[0].ElementId));
        Assert.False(FamilyNested.CanLeaveOut(swept, swept.Sweeps[0].ElementId));
    }

    private static FamilyRevolution FamilyRevolutionOf() => Assert.Single(FamilyModelBuilder.Build(SyntheticRevolution.Cylinder()).Item1!.Revolutions);

    // An instance inside takes plain forms of the frame only: no cut, no instance of its own (one level), and no material that the
    // frame's host gives it.
    [Fact]
    public void AnInstanceInsideThatDrawsPlainFormsIsTaken() => Assert.True(FamilyNested.DrawsPlainForms(State(Shape())));

    [Fact]
    public void AnInstanceInsideThatCutsIsRefused() =>
        Assert.False(FamilyNested.DrawsPlainForms(State(new NestedShape
        {
            Link = new(999, 1, 5, new Dictionary<long, long>()), Model = new FamilyModel([], [], []), IsCutter = true,
            Formulas = new FamilyFormulas(null!, null!, new Dictionary<long, FamilyFormulas.Row>(), []),
            TypeValues = new Dictionary<long, double>(),
        })));

    [Fact]
    public void AnInstanceInsideThatHoldsInstancesOfItsOwnIsRefused()
    {
        var shape = new NestedShape
        {
            Link = new(999, 1, 5, new Dictionary<long, long>()), Model = new FamilyModel([], [], []),
            Formulas = new FamilyFormulas(null!, null!, new Dictionary<long, FamilyFormulas.Row>(), []),
            TypeValues = new Dictionary<long, double>(),
            Inner = new NestedInner(new FamilyPreparation(null, null, [], null), SyntheticFamily.Leaf()),
        };

        Assert.False(FamilyNested.DrawsPlainForms(State(shape)));
    }

    // An instance inside that is not computed is taken along only where the frame gives it no number and it is no drawing: what the
    // frame's types give it would be lost. Whether its faces are refined does not decide it.
    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public void OnlyAnInstanceThatTakesNothingFromTheFrameIsTakenAlong(bool given, bool drawing, bool taken) =>
        Assert.Equal(taken, FamilyNested.IsTakenAlong(new CarriedInstance([],
            given ? new Dictionary<long, double?> { [1] = 2 } : [], new("unsupported-construct", "taken"), Drawing: drawing)));

    // A material the frame gives the instance is no reason to refuse it here: the shape drawn at the saved type is compared with the
    // stored one with its materials (ElementMeshes.ComputedInner), and the instance is refused there where they differ.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnInstanceInsideWhoseMaterialTheFrameGivesItIsLeftToTheSavedTypeCheck(bool given)
    {
        var state = State(Shape(new FamilyModel([], [], [Form(300)])), given ? new long[] { 300 } : []);

        Assert.True(FamilyNested.DrawsPlainForms(state));
    }

    // The offsets of a hold that the loaded family places: as saved for a type that gives the instance what the saved one does, and
    // none where the loaded family cannot place them.
    [Fact]
    public void TheOffsetsOfAHoldAreAsSavedForATypeThatGivesTheInstanceWhatTheSavedOneDoes()
    {
        var held = new FamilyHeldPlane(70, [300], "face 17 of instance 70 measured by 1") { Offsets = [new(17, 0, 0.75, 0)] };
        var calc = new FamilyHeldPlaces.HeldCalc(held, new FamilyPlacement(70, 1, 1, [0, 0, 0], Basis, null), Shape(), [], [900], []);
        var saved = new Dictionary<long, double> { [300] = 1 };

        // The loaded family has no symbol of the instance to stand it by: a type that moves what the hold reads has no offsets.
        var records = SyntheticFamily.Leaf() with { Symbols = [new FamilySymbolRecord(1, 12345, [], new Dictionary<int, FamilyLocalPlane>())] };
        var same = FamilyHeldPlaces.OffsetsAt(calc, records, new Dictionary<long, double> { [300] = 1 }, saved, [0]);
        var moved = FamilyHeldPlaces.OffsetsAt(calc, records, new Dictionary<long, double> { [300] = 2 }, saved, [0]);

        Assert.Equal([0.75], same);
        Assert.Null(moved);
    }
}
