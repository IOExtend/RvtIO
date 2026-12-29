using System.Reflection;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The nullable identity and reference fields of <see cref="Element"/> keep their presence in one shared word; they read,
/// write and copy as plain nullable properties did.</summary>
public class ElementPackedNullableTests
{
    private static readonly string[] IntProperties =
    [
        "SerializedCreatedPhaseId", "SerializedDemolishedPhaseId", "InstanceSymbolId", "AssocSketchPlaneId", "DocumentAccessHandle",
        "SerializedFamilyId", "SerializedUnplacedOwnerId", "SerializedOwnerDbViewId", "NativeHeaderCategoryId", "NativeHeaderDesignOptionId",
        "SerializedOwningElementId", "SerializedGroupId", "NativeCellListTag", "NativeRecordClass", "NativeMasterSymbolId", "CategoryId",
        "SketchLoopKey", "HostId", "SerializedHostId", "WorksetId",
    ];

    private static readonly string[] GuidProperties = ["SerializedExportId", "SerializedHandleExportId"];

    private static PropertyInfo Property(string name) =>
        typeof(Element).GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;

    private static IEnumerable<(PropertyInfo Property, object Value)> Packed()
    {
        int i = 1;
        foreach (string name in IntProperties) yield return (Property(name), -i++);
        yield return (Property("OriginalElementId"), 5_000_000_000L);
        foreach (string name in GuidProperties) yield return (Property(name), new Guid(i++, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11));
    }

    [Fact]
    public void EveryPackedPropertyStartsAbsentAndKeepsItsOwnValue()
    {
        var element = new Element();
        var packed = Packed().ToArray();
        Assert.Equal(23, packed.Length);
        foreach (var (property, _) in packed) Assert.Null(property.GetValue(element));

        foreach (var (property, value) in packed) property.SetValue(element, value);
        foreach (var (property, value) in packed) Assert.Equal(value, property.GetValue(element));

        // clearing one leaves the others as they were
        foreach (var (cleared, _) in packed)
        {
            var copy = element.ShallowCopy();
            cleared.SetValue(copy, null);
            foreach (var (property, value) in packed)
                Assert.Equal(property == cleared ? null : value, property.GetValue(copy));
            Assert.Equal(packed.First(p => p.Property == cleared).Value, cleared.GetValue(element));
        }
    }

    [Fact]
    public void ZeroAndTheMinimumAreValuesNotAbsence()
    {
        var element = new Element
        {
            HostId = 0,
            CategoryId = int.MinValue,
            NativeRecordClass = -1,
            OriginalElementId = 0,
            SerializedExportId = Guid.Empty,
        };

        Assert.Equal(0, element.HostId);
        Assert.Equal(int.MinValue, element.CategoryId);
        Assert.Equal(-1, element.NativeRecordClass);
        Assert.Equal(0L, element.OriginalElementId);
        Assert.Equal(Guid.Empty, element.SerializedExportId);
        Assert.Null(element.WorksetId);
        Assert.Null(element.SerializedHandleExportId);

        element.HostId = null;
        element.HostId = 7;
        Assert.Equal(7, element.HostId);
    }

    [Fact]
    public async Task SettingDifferentFieldsOfOneElementFromTwoThreadsLosesNoPresence()
    {
        var packed = Packed().ToArray();
        for (int round = 0; round < 2_000; round++)
        {
            var element = new Element();
            using var gate = new Barrier(2);
            var halves = new[] { packed.Where((_, i) => i % 2 == 0).ToArray(), packed.Where((_, i) => i % 2 == 1).ToArray() };
            var tasks = halves.Select(half => Task.Run(() =>
            {
                gate.SignalAndWait();
                foreach (var (property, value) in half) property.SetValue(element, value);
            })).ToArray();
            await Task.WhenAll(tasks);
            foreach (var (property, value) in packed) Assert.Equal(value, property.GetValue(element));
        }
    }
}
