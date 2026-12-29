using System.Collections;
using System.Reflection;
using RvtIO.Ifc;
using Xunit;

namespace RvtIO.Tests;

public class IfcExporterMeshPointCacheTests
{
    private static Func<double[], int> NewPointCache(IfcExporter exporter, StepWriter writer)
    {
        var method = typeof(IfcExporter).GetMethod("CreatePointCache", BindingFlags.Instance | BindingFlags.NonPublic)!;
        return (Func<double[], int>)method.Invoke(exporter, [writer, null, 0d, 0d, 0d])!;
    }

    private static int MemoCount(Func<double[], int> pointId)
    {
        object target = pointId.Target!;
        var field = target.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .First(field => field.FieldType.IsGenericType
                && field.FieldType.GetGenericArguments()[0] == typeof((double, double, double)));
        return ((IDictionary)field.GetValue(target)!).Count;
    }

    /// <summary>Raw points that all weld to the point of the node keep its id after the answer memo is full.</summary>
    [Fact]
    public void ManyWeldableRawPointsKeepTheirPointAndTheAnswerMemoStaysBounded()
    {
        var writer = new StepWriter();
        var pointId = NewPointCache(new IfcExporter(), writer);
        int first = pointId([2d, 3d, 4d]);
        const int lookups = 10000;
        for (int i = 1; i <= lookups; i++)
            Assert.Equal(first, pointId([2d + i * 4e-8, 3d, 4d]));
        int limit = (int)typeof(IfcExporter).GetField("MeshPointAnswerLimit", BindingFlags.NonPublic | BindingFlags.Static)!.GetRawConstantValue()!;
        Assert.InRange(MemoCount(pointId), 1, limit);
        Assert.Equal(1, writer.EntityCount);
    }

    /// <summary>The shared origin, whose id can be smaller than the cached ones, still clears earlier answers.</summary>
    [Fact]
    public void SharedOriginClearsEarlierAnswers()
    {
        var exporter = new IfcExporter();
        var writer = new StepWriter();
        int origin = NewPointCache(exporter, writer)([0d, 0d, 0d]);
        var pointId = NewPointCache(exporter, writer);
        int near = pointId([0.0006, 0d, 0d]);
        Assert.NotEqual(origin, near);
        Assert.Equal(near, pointId([0.0002, 0d, 0d]));
        Assert.Equal(origin, pointId([0d, 0d, 0d]));
        Assert.Equal(origin, pointId([0.0002, 0d, 0d]));
    }
}
