using System.Reflection;
using System.Runtime.CompilerServices;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

public class NativeParameterStoreTests
{
    [Fact]
    public void ScratchRoundTripPreservesOrderedValuesFlagsAndTypedEntities()
    {
        using var scratch = new MemoryStream();
        var store = new NativeParameterStore(new PartitionChunks.Backing(scratch));
        const string unpairedSurrogate = "\uD800";
        var parameter = new TfBlockDeserializer.NativeParams
        {
            RootParameterStoresComplete = true,
            TailWalkComplete = true,
            CellClasses = [17, 17, 42],
            PhaseStatusPresentation = [0, 2, 1, 1],
            RoofExtrusionFaceTags = [],
            ExtensibleStorage = [new ExtensibleStorageEntity(Guid.Empty, "schema", new Dictionary<string, object?>
                { ["value"] = 7 })],
            Doubles = { (1, -0.0), (1, double.NaN) },
            Ints = { (2, int.MinValue) },
            Strings = { (2, unpairedSurrogate), (2, "") },
            ElementIds = { (3, -1) },
            Fields = { ["count"] = 6 },
            DoubleFields = { ["length"] = double.PositiveInfinity },
            StringFields = { ["name"] = "Клапан" },
            NamedParams = { new(1, null, 1.5, -1, 3, true, false), new(2, "", -3, 2, 1, false, true) },
        };
        store[5] = parameter;
        store[7] = new TfBlockDeserializer.NativeParams();

        Assert.True(store.TryGetValue(5, out var restored));
        Assert.NotSame(parameter, restored);
        Assert.True(restored.RootParameterStoresComplete);
        Assert.True(restored.TailWalkComplete);
        Assert.Equal(parameter.CellClasses, restored.CellClasses);
        Assert.Equal(parameter.PhaseStatusPresentation, restored.PhaseStatusPresentation);
        Assert.Empty(restored.RoofExtrusionFaceTags!);
        Assert.Same(parameter.ExtensibleStorage, restored.ExtensibleStorage);
        Assert.Equal(parameter.Doubles, restored.Doubles);
        Assert.Equal(BitConverter.DoubleToInt64Bits(-0.0), BitConverter.DoubleToInt64Bits(restored.Doubles[0].Value));
        Assert.Equal(parameter.Ints, restored.Ints);
        Assert.Equal(parameter.Strings, restored.Strings);
        Assert.Equal(parameter.ElementIds, restored.ElementIds);
        Assert.Equal(parameter.Fields, restored.Fields);
        Assert.Equal(parameter.DoubleFields, restored.DoubleFields);
        Assert.Equal(parameter.StringFields, restored.StringFields);
        Assert.Equal(parameter.NamedParams, restored.NamedParams);
        Assert.Equal(new uint[] { 5, 7 }, store.Select(entry => entry.Key));
        Assert.Null(store[7].CellClasses);
        Assert.Null(store[7].PhaseStatusPresentation);
        Assert.Null(store[7].RoofExtrusionFaceTags);
        Assert.False(store.TryGetValue(9, out _));
    }

    [Fact]
    public void ScratchLeavesMissingTypedFieldsUnallocated()
    {
        using var scratch = new MemoryStream();
        var store = new NativeParameterStore(new PartitionChunks.Backing(scratch));
        var source = new TfBlockDeserializer.NativeParams { Fields = { ["integer"] = 14 } };
        store[1] = source;

        Assert.Null(source.CapturedDoubleFields);
        Assert.Null(source.CapturedStringFields);
        var restored = store[1];
        Assert.Equal(14, restored.Fields["integer"]);
        Assert.Null(restored.CapturedDoubleFields);
        Assert.Null(restored.CapturedStringFields);
    }

    [Fact]
    public void ScratchRejectsAnInvalidFieldNameIndexEncoding()
    {
        using var scratch = new MemoryStream();
        var store = new NativeParameterStore(new PartitionChunks.Backing(scratch));
        store[1] = new TfBlockDeserializer.NativeParams { Fields = { ["field"] = 4 } };
        scratch.Position = 3 * sizeof(int); // Skip the reference, integer and named-field counts.
        scratch.Write([0xff, 0xff, 0xff, 0xff, 0xff]);

        Assert.Throws<InvalidDataException>(() => store[1]);
        Assert.Throws<InvalidDataException>(() => store.VisitProjectReferences(1, _ => { }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ProjectReferencesPreserveIntegerFieldOrderWithoutUsingOtherParameterTypes(bool archived)
    {
        using var scratch = new MemoryStream();
        var store = new NativeParameterStore(archived ? new PartitionChunks.Backing(scratch) : null);
        var indexedNames = new TfBlockDeserializer.NativeParams();
        for (int i = 0; i < 140; i++) indexedNames.Fields.Add($"field{i}", i);
        store[1] = indexedNames;
        store[2] = new TfBlockDeserializer.NativeParams
        {
            ElementIds = { (1, -1), (1, 91), (2, 91) },
            Ints = { (1, 501) },
            Strings = { (2, "unused") },
            Fields = { ["field139"] = 0, [new string('x', 513)] = 75, ["field1"] = -8 },
            DoubleFields = { ["noninteger"] = 63 },
        };

        var references = new List<long>();
        store.VisitProjectReferences(2, references.Add);
        store.VisitProjectReferences(3, references.Add);
        Assert.Equal([-1L, 91L, 91L, 501L, 0L, 75L, -8L], references);

        store[2] = new TfBlockDeserializer.NativeParams { ElementIds = { (7, 52) } };
        references.Clear();
        store.VisitProjectReferences(2, references.Add);
        Assert.Equal([52L], references);
    }

    [Fact]
    public void ScratchUpdateReplacesTheRecordWithoutChangingItsOrder()
    {
        using var scratch = new MemoryStream();
        var store = new NativeParameterStore(new PartitionChunks.Backing(scratch));
        store[3] = new TfBlockDeserializer.NativeParams();
        store[5] = new TfBlockDeserializer.NativeParams();

        var record = store[3];
        record.Fields["m_dbViewTypeId"] = 7;
        store[3] = record;

        Assert.Equal(new uint[] { 3, 5 }, store.Keys);
        Assert.Equal(7, store[3].Fields["m_dbViewTypeId"]);
    }

    [Fact]
    public void DefiningGroupInstancesFollowsRecordReplacement()
    {
        using var scratch = new MemoryStream();
        var store = new NativeParameterStore(new PartitionChunks.Backing(scratch));
        string field = NativeParameterStore.DefiningGroupInstanceField;
        store[1] = new TfBlockDeserializer.NativeParams { Fields = { [field] = 11 } };
        store[2] = new TfBlockDeserializer.NativeParams { Fields = { [field] = -1 } };
        store[3] = new TfBlockDeserializer.NativeParams { Fields = { [field] = 17 } };

        Assert.Equal(new[] { 11, 17 }, store.DefiningGroupInstances());

        store[1] = new TfBlockDeserializer.NativeParams();
        store[3] = new TfBlockDeserializer.NativeParams { Fields = { [field] = 21 } };
        Assert.Equal(21, Assert.Single(store.DefiningGroupInstances()));
        store.Clear();
        Assert.Empty(store.DefiningGroupInstances());
    }

    [Fact]
    public void ScratchUsesOneNameAcrossTypedFieldsAndPreservesLiteralNames()
    {
        using var scratch = new MemoryStream();
        var store = new NativeParameterStore(new PartitionChunks.Backing(scratch));
        const string shared = "1333:m_definingGroupInstId";
        string literal = new string('x', 512) + "\uD800";
        store[1] = new TfBlockDeserializer.NativeParams
        {
            Fields = { [shared] = 6, [literal] = 7, [shared.ToUpperInvariant()] = 8 },
            DoubleFields = { [shared] = 1.25 },
            StringFields = { [shared] = "value" },
        };
        store[2] = new TfBlockDeserializer.NativeParams { Fields = { [shared] = 9 } };

        var restored = store[1];
        Assert.Equal(new[] { shared, literal, shared.ToUpperInvariant() }, restored.Fields.Keys);
        Assert.Equal(7, restored.Fields[literal]);
        Assert.Equal(1.25, restored.DoubleFields[shared]);
        Assert.Equal("value", restored.StringFields[shared]);
        Assert.Same(restored.Fields.Keys.First(), store[2].Fields.Keys.Single());
    }

    // The scratch layout names the fields it writes. A record that has any other field must not lose it.
    [Fact]
    public void ScratchKeepsEveryOptionalFieldOfARecord()
    {
        using var scratch = new MemoryStream();
        var store = new NativeParameterStore(new PartitionChunks.Backing(scratch));
        var properties = typeof(TfBlockDeserializer.NativeParams)
            .GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(property => property.SetMethod != null).ToList();
        var lost = new List<string>();
        var empty = new TfBlockDeserializer.NativeParams();
        for (int i = 0; i < properties.Count; i++)
        {
            var record = new TfBlockDeserializer.NativeParams();
            properties[i].SetValue(record, Sample(properties[i].PropertyType));
            store[(uint)i] = record;
            if (Equals(properties[i].GetValue(store[(uint)i]), properties[i].GetValue(empty)))
                lost.Add(properties[i].Name);
        }

        Assert.NotEmpty(properties);
        Assert.Empty(lost);
    }

    // A value of the type that differs from the one a new record holds.
    private static object Sample(Type type)
    {
        if (type == typeof(bool) || type == typeof(bool?)) return true;
        if (Nullable.GetUnderlyingType(type) is { } underlying) return RuntimeHelpers.GetUninitializedObject(underlying);
        if (type.IsArray) return Array.CreateInstance(type.GetElementType()!, 1);
        if (type.IsInterface) return Array.CreateInstance(type.GetGenericArguments()[0], 1);
        return type.GetConstructor(Type.EmptyTypes) != null ? Activator.CreateInstance(type)!
            : RuntimeHelpers.GetUninitializedObject(type);
    }

    [Fact]
    public void ReusingBufferKeepsSmallRecordsShortAfterALargeRecord()
    {
        using var scratch = new MemoryStream();
        var store = new NativeParameterStore(new PartitionChunks.Backing(scratch));
        store[1] = new TfBlockDeserializer.NativeParams();
        long emptySize = scratch.Length;
        string largeValue = new('а', 100_000);
        store[2] = new TfBlockDeserializer.NativeParams { Strings = { (10, largeValue) } };
        long largeEnd = scratch.Length;
        store[3] = new TfBlockDeserializer.NativeParams();

        Assert.Equal(emptySize, scratch.Length - largeEnd);
        Assert.Equal(largeValue, Assert.Single(store[2].Strings).Value);
        Assert.Empty(store[3].Strings);
    }
}
