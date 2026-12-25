using RvtIO.Families;
using RvtIO.Meshes;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

// A loaded family that holds a form of its own beside an instance of another loaded family (FamilyNested.PrepareInstances): the frame is a
// cylinder (its width and height are the labels of the cylinder) that a type of the host shows, hides and paints, with a second cylinder
// inside it, which is an instance the frame gives its numbers to.
public partial class FamilyTypeProgramTests
{
    private const int OwnForm = 50;
    private const long OfTheFrameShown = 810, OfTheFrameFinish = 811, InnerFinish = 812, OfInnerFinish = 813;

    // The frame's own cylinder takes the width and the height of the frame; the cylinder inside has the same ones and stands at (0.5, 0, 1).
    // <ownShown>/<ownFinished> give the own form a parameter that shows it or paints it, <innerFinished> gives the inner cylinder one.
    private static (FamilyPreparation Prepared, FamilyRecords Host) FramedWithOwnForm(bool ownShown, bool ownFinished, bool innerFinished = false,
        bool joined = false)
    {
        var cylinder = Model(SyntheticRevolution.Cylinder());
        // A cylinder cut by a void with a box beside it, as a loaded family of its own forms holds them.
        if (joined) cylinder = LoadedWith(Revolved(), Notch, BoxBeside, voided: true);
        // The inner cylinder is the loaded family, which paints its form by InnerFinish when asked to.
        var inside = Model(SyntheticRevolution.Cylinder());
        inside = inside with
        {
            Revolutions = [.. inside.Revolutions.Select(turned => turned with { MaterialParameterId = innerFinished ? InnerFinish : null })],
        };
        var insideRows = new Dictionary<long, FamilyFormulas.Row>
        {
            [SyntheticSweep.Width] = new(SyntheticSweep.Width, StorageType.Double, null, false, new(1)),
            [SyntheticSweep.Height] = new(SyntheticSweep.Height, StorageType.Double, null, false, new(2)),
            [InnerFinish] = new(InnerFinish, StorageType.Integer, null, false, new(7)),
        };
        var insideShape = new NestedShape
        {
            Link = new(998, 1, 6, new Dictionary<long, long>
            {
                [OfFrameRadius] = SyntheticSweep.Width, [OfFrameHeight] = SyntheticSweep.Height, [OfInnerFinish] = InnerFinish,
            }),
            Model = inside, Formulas = new FamilyFormulas(null!, null!, insideRows, []),
            TypeValues = new Dictionary<long, double> { [SyntheticSweep.Width] = 1, [SyntheticSweep.Height] = 2, [InnerFinish] = 7 },
        };
        int first = cylinder.Variables.Count;
        var frameModel = cylinder with
        {
            Variables = [.. cylinder.Variables, new(0.5, true), new(0, true), new(1, true)],
            Revolutions = [.. cylinder.Revolutions.Select(turned => turned with
            {
                VisibilityParameterId = ownShown ? LoadedShown : null, MaterialParameterId = ownFinished ? LoadedFinish : null,
            })],
        };
        var innerPlace = new FamilyPlacement(Inside, InnerSymbol, InnerSymbol, [first, first + 1, first + 2], Identity, null);
        frameModel = frameModel with { Placements = [innerPlace] };
        var frameRecords = SyntheticFamily.Leaf() with
        {
            Associations = innerFinished
                ? [new(Inside, OfFrameRadius, SyntheticSweep.Width), new(Inside, OfFrameHeight, SyntheticSweep.Height), new(Inside, OfInnerFinish, LoadedFinish)]
                : [new(Inside, OfFrameRadius, SyntheticSweep.Width), new(Inside, OfFrameHeight, SyntheticSweep.Height)],
            Symbols = [new FamilySymbolRecord(InnerSymbol, 998, [], new Dictionary<int, FamilyLocalPlane>())],
        };
        var savedFrame = new Dictionary<long, double>
        {
            [SyntheticSweep.Width] = 1, [SyntheticSweep.Height] = 2, [LoadedShown] = 1, [LoadedFinish] = 7,
        };
        var framePositions = frameModel.Variables.Select(variable => variable.Stored).ToArray();
        var (found, refusal) = FamilyNested.Solve(insideShape, innerPlace, frameRecords, savedFrame, framePositions);
        Assert.True(found != null, refusal?.ToString());
        var innerStored = FamilyNested.Faces(found, innerPlace).DistinctBy(face => (face.ElementId, face.Key))
            .ToDictionary(face => (face.ElementId, face.Key), face => new GeoFace([0, 0, 0], [0, 0, 1]) { RenderStyleId = 7 });
        var innerState = new NestedPlacementState(insideShape, innerStored) { Given = FamilyNested.GivenByHost(insideShape, innerPlace, frameRecords) };

        var frameRows = new Dictionary<long, FamilyFormulas.Row>
        {
            [SyntheticSweep.Width] = new(SyntheticSweep.Width, StorageType.Double, null, false, new(1)),
            [SyntheticSweep.Height] = new(SyntheticSweep.Height, StorageType.Double, null, false, new(2)),
            [LoadedShown] = new(LoadedShown, StorageType.Integer, null, false, new(1)),
            [LoadedFinish] = new(LoadedFinish, StorageType.Integer, null, false, new(7)),
        };
        var ownFaces = new Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace>();
        var positions = frameModel.Variables.Select(variable => variable.Stored).ToArray();
        var voids = frameModel.Combinations.SelectMany(combination => combination.Voids).ToHashSet();
        foreach (var turned in frameModel.Revolutions)
            FamilyRevolutionBuilder.Faces(turned, positions, key =>
            {
                ownFaces.TryAdd((turned.ElementId, key), new GeoFace([0, 0, 0], [0, 0, 1]) { RenderStyleId = 7 });
                return 0;
            });
        foreach (var box in frameModel.Extrusions.Where(box => !voids.Contains(box.ElementId)))
            FamilyExtrusionBuilder.Faces(box, positions, key =>
            {
                ownFaces.TryAdd((box.ElementId, key), new GeoFace([0, 0, 0], [0, 0, 1]) { RenderStyleId = 7 });
                return 0;
            }, 0, frameModel.Combinations.Count > 0);
        var preparedFrame = new FamilyPreparation(frameModel, ownFaces, [], null)
        {
            Nested = new Dictionary<int, NestedPlacementState> { [Inside] = innerState },
        };
        var link = new Dictionary<long, long>
        {
            [OfTheInstanceRadius] = SyntheticSweep.Width, [OfTheInstanceHeight] = SyntheticSweep.Height,
            [OfTheInstanceShown] = LoadedShown, [OfTheInstanceFinish] = LoadedFinish,
        };
        var frameShape = new NestedShape
        {
            Link = new(999, 1, 5, link), Model = frameModel, Formulas = new FamilyFormulas(null!, null!, frameRows, []), TypeValues = savedFrame,
            Inner = new NestedInner(preparedFrame, frameRecords),
        };
        var host = SyntheticFamily.Leaf() with
        {
            Associations =
            [
                new(Standing, OfTheInstanceRadius, HostRadius), new(Standing, OfTheInstanceHeight, HostHeight),
                new(Standing, OfTheInstanceShown, HostShown), new(Standing, OfTheInstanceFinish, HostFinish),
            ],
            Symbols = [new FamilySymbolRecord(NestedSymbol, 999, [], new Dictionary<int, FamilyLocalPlane>())],
        };
        var placement = new FamilyPlacement(Standing, NestedSymbol, NestedSymbol, [0, 1, 2], Identity, null);
        var model = new FamilyModel([new(1.5, true), new(0.25, true), new(2, true)], [], []) { Placements = [placement] };
        var state = new NestedPlacementState(frameShape, ownFaces) { Given = FamilyNested.GivenByHost(frameShape, placement, host) };
        return (new FamilyPreparation(model, new Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace>(), [Standing], null)
        {
            Nested = new Dictionary<int, NestedPlacementState> { [Standing] = state },
        }, host);
    }

    private static (long, double)[] Frame(double radius, double height, double shown, double finish) =>
        [(HostRadius, radius), (HostHeight, height), (HostShown, shown), (HostFinish, finish)];

    private static int[] MaterialsOf(RvtFamilyTypeMeshes computed) =>
        [.. computed.Elements!.SelectMany(element => element.Meshes).Select(mesh => mesh.MaterialId).Distinct().Order()];

    // A form of the frame is drawn in the material the host's type gives it; the cylinder inside has its own.
    [SkippableFact]
    public void AFormOfALoadedFamilyBesideAnInstanceTakesTheMaterialOfTheType()
    {
        var (prepared, host) = FramedWithOwnForm(ownShown: false, ownFinished: true);

        var codes = AssertSameNested(prepared, host, Frame(1, 2, 1, 7), Frame(1, 2, 1, 8), Frame(1.2, 2, 1, 9));

        Assert.Equal(["", "", ""], codes);
        int[] used(double finish) => MaterialsOf(ElementMeshes.ComputeShape(prepared, host,
            new Dictionary<long, double> { [HostRadius] = 1, [HostHeight] = 2, [HostShown] = 1, [HostFinish] = finish }, MaterialOf, ElementMeshes.SmoothFacets));
        Assert.Equal([7], used(7));
        Assert.Equal([7, 8], used(8));
        Assert.Equal([7, 9], used(9));
    }

    // A type that hides the form of the frame draws the cylinder inside alone; one that shows it draws both.
    [SkippableFact]
    public void AFormOfALoadedFamilyBesideAnInstanceFollowsItsVisibility()
    {
        var (prepared, host) = FramedWithOwnForm(ownShown: true, ownFinished: false);

        var codes = AssertSameNested(prepared, host, Frame(1, 2, 1, 7), Frame(1, 2, 0, 7));

        Assert.Equal(["", ""], codes);
        var shown = ElementMeshes.ComputeShape(prepared, host, new Dictionary<long, double> { [HostRadius] = 1, [HostHeight] = 2, [HostShown] = 1, [HostFinish] = 7 },
            MaterialOf, ElementMeshes.SmoothFacets);
        var hidden = ElementMeshes.ComputeShape(prepared, host, new Dictionary<long, double> { [HostRadius] = 1, [HostHeight] = 2, [HostShown] = 0, [HostFinish] = 7 },
            MaterialOf, ElementMeshes.SmoothFacets);
        Assert.True(Bounds(shown)[0] < Bounds(hidden)[0] - 0.4);
    }

    // A number the type gives that is no material leaves the face with what it has without one, as in C#; the inner cylinder is given its
    // material through the frame.
    [SkippableTheory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public void AMaterialTheHostGivesThroughTheFrameIsTheOneOfTheType(bool ownFinished, bool innerFinished)
    {
        var (prepared, host) = FramedWithOwnForm(ownShown: false, ownFinished, innerFinished);

        var codes = AssertSameNested(prepared, host, Frame(1, 2, 1, 7), Frame(1, 2, 1, 8), Frame(1, 2, 1, 55), Frame(1, 2, 1, -1), Frame(1, 2, 1, 0));

        Assert.Equal(["", "", "", "", ""], codes);
        int[] used(double finish) => MaterialsOf(ElementMeshes.ComputeShape(prepared, host,
            new Dictionary<long, double> { [HostRadius] = 1, [HostHeight] = 2, [HostShown] = 1, [HostFinish] = finish }, MaterialOf, ElementMeshes.SmoothFacets));
        int[] saved = used(7), other = used(8);
        Assert.Equal([7], saved);
        Assert.Equal(ownFinished && innerFinished ? [8] : [7, 8], other);
    }

    // A void of the loaded family cuts the form it is joined to and nothing else: the instance inside is drawn whole, as the page draws it.
    [SkippableFact]
    public void AFormJoinedToAVoidBesideAnInstanceIsComputedAsInCSharp()
    {
        var (prepared, host) = FramedWithOwnForm(ownShown: false, ownFinished: true, joined: true);

        var codes = AssertSameNested(prepared, host, Frame(1, 2, 1, 7), Frame(1, 2, 1, 8), Frame(1.3, 2.5, 1, 9));

        Assert.Equal(["", "", ""], codes);
    }
}
