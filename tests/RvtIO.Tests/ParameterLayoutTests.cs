using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The storage type and the flags of a <see cref="Parameter"/> share one field: each of them still reads back what was
/// written, alone and together with the others.</summary>
public class ParameterLayoutTests
{
    private static readonly (string Name, Func<Parameter, bool> Get, Action<Parameter, bool> Set)[] Flags =
    [
        (nameof(Parameter.IsReadOnly), parameter => parameter.IsReadOnly, (parameter, value) => parameter.IsReadOnly = value),
        (nameof(Parameter.IsApproximate), parameter => parameter.IsApproximate, (parameter, value) => parameter.IsApproximate = value),
        (nameof(Parameter.FromNativeFields), parameter => parameter.FromNativeFields, (parameter, value) => parameter.FromNativeFields = value),
        (nameof(Parameter.HasNoRevitValue), parameter => parameter.HasNoRevitValue, (parameter, value) => parameter.HasNoRevitValue = value),
        (nameof(Parameter.HasResolvedZeroElementId), parameter => parameter.HasResolvedZeroElementId,
            (parameter, value) => parameter.HasResolvedZeroElementId = value),
    ];

    [Fact]
    public void NewParameterHasNoStorageTypeAndNoFlags()
    {
        var parameter = new Parameter();

        Assert.Equal(StorageType.None, parameter.StorageType);
        Assert.All(Flags, flag => Assert.False(flag.Get(parameter)));
    }

    [Fact]
    public void EachFlagIsSetAndClearedWithoutTouchingTheOthersOrTheStorageType()
    {
        foreach (var storageType in Enum.GetValues<StorageType>())
            for (int index = 0; index < Flags.Length; index++)
            {
                var parameter = new Parameter { StorageType = storageType };
                Flags[index].Set(parameter, true);

                Assert.Equal(storageType, parameter.StorageType);
                for (int other = 0; other < Flags.Length; other++)
                    Assert.Equal(other == index, Flags[other].Get(parameter));

                foreach (var flag in Flags) flag.Set(parameter, true);
                Flags[index].Set(parameter, false);

                Assert.Equal(storageType, parameter.StorageType);
                for (int other = 0; other < Flags.Length; other++)
                    Assert.Equal(other != index, Flags[other].Get(parameter));
            }
    }

    [Fact]
    public void StorageTypeIsReplacedWithoutTouchingTheFlags()
    {
        var parameter = new Parameter { StorageType = StorageType.ElementId, IsReadOnly = true, FromNativeFields = true };

        foreach (var storageType in Enum.GetValues<StorageType>())
        {
            parameter.StorageType = storageType;

            Assert.Equal(storageType, parameter.StorageType);
            Assert.True(parameter.IsReadOnly);
            Assert.False(parameter.IsApproximate);
            Assert.True(parameter.FromNativeFields);
            Assert.False(parameter.HasNoRevitValue);
            Assert.False(parameter.HasResolvedZeroElementId);
        }
    }

    [Fact]
    public void SettingAValueClearsOnlyTheFlagsThatDescribeTheOldValue()
    {
        var parameter = new Parameter { StorageType = StorageType.ElementId };
        foreach (var flag in Flags) flag.Set(parameter, true);

        parameter.Value = 7;

        Assert.Equal(StorageType.ElementId, parameter.StorageType);
        Assert.True(parameter.IsReadOnly);
        Assert.True(parameter.IsApproximate);
        Assert.True(parameter.FromNativeFields);
        Assert.False(parameter.HasNoRevitValue);
        Assert.False(parameter.HasResolvedZeroElementId);
    }

    [Fact]
    public void ShallowCopyKeepsTheStorageTypeAndTheFlagsOfTheSource()
    {
        var parameter = new Parameter { StorageType = StorageType.Double, Value = 1.5, IsReadOnly = true, IsApproximate = true };
        parameter.HasNoRevitValue = true;

        var copy = parameter.ShallowCopy(2.5);
        copy.IsReadOnly = false;

        Assert.Equal(StorageType.Double, copy.StorageType);
        Assert.True(copy.IsApproximate);
        Assert.True(copy.HasNoRevitValue);
        Assert.False(copy.IsReadOnly);
        Assert.True(parameter.IsReadOnly);
    }

    /// <summary>Passes that run in parallel set different flags of one parameter; with a field per flag neither write was lost.</summary>
    [Fact]
    public void WritersOfDifferentFlagsOfOneParameterDoNotLoseEachOthersWrite()
    {
        const int rounds = 200_000;
        var parameter = new Parameter();
        int lost = 0;

        Parallel.For(0, Flags.Length + 1, writer =>
        {
            for (int round = 0; round < rounds; round++)
            {
                bool value = (round & 1) == 0;
                if (writer == Flags.Length)
                {
                    var storageType = value ? StorageType.String : StorageType.Integer;
                    parameter.StorageType = storageType;
                    if (parameter.StorageType != storageType) Interlocked.Increment(ref lost);
                    continue;
                }
                Flags[writer].Set(parameter, value);
                if (Flags[writer].Get(parameter) != value) Interlocked.Increment(ref lost);
            }
        });

        Assert.Equal(0, lost);
    }

    [Fact]
    public void ParameterAddsOnlyTheIdAndOneWordToItsThreeReferences()
    {
        const int count = 1000;
        var parameters = new Parameter[count];
        _ = new Parameter();

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int index = 0; index < count; index++) parameters[index] = new Parameter();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;

        // The object header and the method table, three references, then the 32-bit id and the 32-bit packed word.
        Assert.Equal((5L * IntPtr.Size + 8) * count, bytes);
        GC.KeepAlive(parameters);
    }
}
