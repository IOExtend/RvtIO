using RvtIO.Internal;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests;

public class BuildingStoreyResolverTests
{
    private static Element Level(int id, double elevation) => new()
    {
        Id = id, CategoryId = -2000240, BoundingBox = [0, 0, elevation, 0, 0, elevation],
    };

    [Theory]
    [InlineData(2, null, 20)]      // the work plane lies on level 2
    [InlineData(null, null, 10)]   // a plane on no datum: the storey at the bottom of the instance
    [InlineData(5, null, 10)]      // a plane on something that is no storey
    [InlineData(2, 1, 10)]         // a stored level outranks the work plane
    public void AnInstanceWithoutALevel_BelongsToTheLevelOfItsWorkPlane(int? datum, int? storedLevel, int expected)
    {
        var instance = new Element
        {
            Id = 4, CategoryId = -2001120, NativeMasterSymbolId = 9, SerializedHostId = 3, BoundingBox = [0, 0, 5, 1, 1, 6],
            Parameters = [new Parameter { Id = -1001952, StorageType = StorageType.ElementId, Value = storedLevel ?? -1 }],
        };
        var elements = new[] { Level(1, 0), Level(2, 12), new Element { Id = 3, SketchPlaneDatumId = datum }, new Element { Id = 5 }, instance }
            .ToDictionary(element => element.Id);
        var resolver = new BuildingStoreyResolver(new() { [1] = 10, [2] = 20 }, elements, defaultStoreyId: 10, buildingId: 1, currentProfile: true);

        Assert.Equal(expected, resolver.Resolve(instance, out bool offStorey));
        Assert.False(offStorey);
    }
}
