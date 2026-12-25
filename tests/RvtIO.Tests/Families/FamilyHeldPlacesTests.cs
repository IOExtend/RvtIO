using RvtIO.Families;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests.Families;

// Where the loaded family of an instance places what the host holds of it (FamilyHeldPlaces.Sources).
public sealed class FamilyHeldPlacesTests
{
    private const int Instance = 70, SymbolId = 71, CentreFrontBack = 4;
    private const long Loaded = 999;

    // The stand the file gives the instance lays the axes of the loaded family along y, -x and z of the host; a profile turned by
    // its symbol turns what the family draws, so the stand it is placed with (FamilyNested.Turned) lays them differently.
    private static readonly double[][] Stood = [[0, -1, 0], [1, 0, 0], [0, 0, 1]];
    private static readonly double[][] Turned = [[0, -1, 0], [0, 0, 1], [-1, 0, 0]];

    // A plane of the loaded family across its y axis, which the host dimensions along x: it is the stand the file gives the
    // instance that lays it there, whether or not the placement of the instance is turned.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APlaneIsFoundWhereTheStandTheFileGivesLaysIt(bool turned)
    {
        var (host, shape, placement) = Setup(Stood, turned ? Turned : Stood);

        var source = Assert.Single(FamilyHeldPlaces.Sources(host, placement, Held(axis: 0), shape, LoadedRecords()) ?? []);

        Assert.Equal(shape.Model.Places[(CentreFrontBack, 1)], source.Variable);
        Assert.Equal(1, source.Sign);
        Assert.Equal(0, source.Stored);
    }

    // The stand of the placement does not say where a plane is: where the file's stand lays no plane across the axis of the
    // dimension, none is found, though a turned placement would lay one there.
    [Fact]
    public void APlaneTheStandTheFileGivesDoesNotLayAcrossTheAxisIsNotFound()
    {
        var (host, shape, placement) = Setup([[1, 0, 0], [0, 1, 0], [0, 0, 1]], Stood);

        Assert.Null(FamilyHeldPlaces.Sources(host, placement, Held(axis: 0), shape, LoadedRecords()));
    }

    // A half turn of the profile lays the axis along the same host axis the other way round; that it turns the planes of the
    // loaded family too is not known, so a hold of one is not sourced.
    [Fact]
    public void APlaneOfAProfileTurnedAHalfTurnIsNotFound()
    {
        var (host, shape, placement) = Setup(Stood, [[0, -1, 0], [-1, 0, 0], [0, 0, -1]]);

        Assert.Null(FamilyHeldPlaces.Sources(host, placement, Held(axis: 0), shape, LoadedRecords()));
    }

    // A face of the stored shape lies at the origin of the instance and the point the symbol gives it; an instance that no type
    // shows stands at no point of the host, so its face is measured from its own origin, as the offsets are.
    [Theory]
    [InlineData(false, 7)]
    [InlineData(true, 2)]
    public void AFaceOfAnInstanceNoTypeShowsIsMeasuredFromItsOwnOrigin(bool standIn, double expected)
    {
        const int Face = 17;
        var (host, shape, placement) = Setup(Stood, Stood);
        host = host with
        {
            Symbols = [host.Symbols![0] with
            {
                Faces = new Dictionary<int, FamilyLocalPlane> { [Face] = new([0, 2, 0], [0, 1, 0]) },
            }],
            Instances = [host.Instances![0] with { Origin = [5, 0, 0] }],
        };
        var held = new FamilyHeldPlane(Instance, [], $"face {Face} of instance {Instance} measured by 1")
        {
            Offsets = [new(Face, 0, 0, 0)],
        };

        var source = Assert.Single(FamilyHeldPlaces.Sources(host, standIn ? placement with { Origin = [] } : placement, held, shape, LoadedRecords()) ?? []);

        // The symbol point (0, 2, 0) is laid along x by the stand: -y of the family goes to x.
        Assert.Equal(expected, source.Plane!.Origin[0], 1e-9);
    }

    private static FamilyRecords LoadedRecords() => SyntheticFamily.Leaf();

    private static FamilyHeldPlane Held(int axis) =>
        new(Instance, [], $"plane {CentreFrontBack} of instance {Instance} measured by 1") { Offsets = [new(CentreFrontBack, axis, 0, 0)] };

    private static (FamilyRecords Host, NestedShape Shape, FamilyPlacement Placement) Setup(double[][] stood, double[][] placed)
    {
        var host = SyntheticFamily.Leaf() with
        {
            Symbols = [new FamilySymbolRecord(SymbolId, Loaded, [], new Dictionary<int, FamilyLocalPlane>
            {
                [CentreFrontBack] = new([0, 0, 0], [0, 1, 0]),
            })],
            Instances = [new FamilyInstanceRecord(Instance, SymbolId, SymbolId, [0, 0, 0], stood, -1, Shown: true)],
        };
        var shape = new NestedShape
        {
            Link = new(Loaded, 1, 5, new Dictionary<long, long>()),
            Model = Assert.IsType<FamilyModel>(FamilyModelBuilder.Build(LoadedRecords()).Model),
            Formulas = new(null!, new WideBlockWalker.Walk(), new Dictionary<long, FamilyFormulas.Row>(), []),
            TypeValues = new Dictionary<long, double>(),
        };
        return (host, shape, new FamilyPlacement(Instance, SymbolId, SymbolId, [0, 0, 0], placed, null));
    }
}
