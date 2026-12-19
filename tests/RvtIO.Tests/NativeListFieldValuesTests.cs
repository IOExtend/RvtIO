using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

public class NativeListFieldValuesTests
{
    [Fact]
    public void ValuesAreListedInTheOrderOfTheKeys_AndFoundByKey_WhateverTheirSign()
    {
        var values = new NativeListFieldValues(new Dictionary<string, int>
        {
            ["527:m_leader"] = int.MinValue, ["160:m_flags"] = -1, ["1794:m_masterSymbolId"] = int.MaxValue, ["37:m_dummy"] = 0,
        });

        string[] keys = ["160:m_flags", "37:m_dummy", "1794:m_masterSymbolId", "527:m_leader"];
        Assert.Equal(keys, values.Keys);
        Assert.Equal([-1, 0, int.MaxValue, int.MinValue], values.Values);
        Assert.Equal(keys.Select(key => Array.IndexOf(TfBlockDeserializer.ListFactFieldKeys, key)).Order(),
            keys.Select(key => Array.IndexOf(TfBlockDeserializer.ListFactFieldKeys, key)));
        Assert.Equal(4, values.Count);
        Assert.True(values.TryGetValue("527:m_leader", out int leader));
        Assert.Equal(int.MinValue, leader);
        Assert.Equal(int.MaxValue, values["1794:m_masterSymbolId"]);
        Assert.Equal(-1, values.GetValueOrDefault("160:m_flags"));
        Assert.Equal(0, values.GetValueOrDefault("174:m_linearDimType"));
        Assert.False(values.TryGetValue("174:m_linearDimType", out _));
        Assert.False(values.ContainsKey("not a key"));
        Assert.Throws<KeyNotFoundException>(() => values["174:m_linearDimType"]);
    }

    [Fact]
    public void EveryKeyOfTheList_IsFoundAmongAllOfThem()
    {
        var keys = TfBlockDeserializer.ListFactFieldKeys.Distinct().ToArray();
        var values = new NativeListFieldValues(keys.Select((key, index) => KeyValuePair.Create(key, index - 7)));
        Assert.All(keys, (key, index) => Assert.Equal(index - 7, values[key]));
    }

    [Fact]
    public void AKeyOutsideTheList_OrGivenTwice_IsRefused()
    {
        Assert.Throws<ArgumentException>(() => new NativeListFieldValues(new Dictionary<string, int> { ["1794:m_notAField"] = 1 }));
        Assert.Throws<ArgumentException>(() => new NativeListFieldValues([KeyValuePair.Create("160:m_flags", 1), KeyValuePair.Create("160:m_flags", 1)]));
    }

    [Fact]
    public void WithReplacesTheValuesOfTheKeysItIsGiven_AndKeepsTheOthers()
    {
        var earlier = new NativeListFieldValues(new Dictionary<string, int> { ["160:m_flags"] = 1, ["527:m_leader"] = 2 });
        var later = earlier.With(new Dictionary<string, int> { ["527:m_leader"] = 3, ["37:m_dummy"] = 4 });
        Assert.Equal(new Dictionary<string, int> { ["160:m_flags"] = 1, ["37:m_dummy"] = 4, ["527:m_leader"] = 3 }, later);
        Assert.Equal(2, earlier["527:m_leader"]);
    }

    [Fact]
    public void ASecondNativePass_KeepsTheFieldsOfTheFirstThatItDoesNotGiveAgain()
    {
        var state = new ParsingState();
        var native = state.NativeParams[1] = new TfBlockDeserializer.NativeParams();
        native.Fields["160:m_flags"] = 1;
        native.Fields["527:m_leader"] = 2;
        var element = new Element { Id = 1 };
        var info = new RevitFileInfo { Elements = [element] };
        ElementBuilder.ApplyNativeParams(info, state);

        native.Fields.Remove("160:m_flags");
        native.Fields["527:m_leader"] = 5;
        ElementBuilder.ApplyNativeParams(info, state);

        Assert.Equal(new Dictionary<string, int> { ["160:m_flags"] = 1, ["527:m_leader"] = 5 }, element.NativeListFields!.Value);
        native.Fields.Clear();
        ElementBuilder.ApplyNativeParams(info, state);
        Assert.Equal(new Dictionary<string, int> { ["160:m_flags"] = 1, ["527:m_leader"] = 5 }, element.NativeListFields!.Value);
    }

    [Fact]
    public void AnElementWithoutListFields_HasNone_AndAnEmptySetStaysEmpty()
    {
        var element = new Element();
        Assert.Null(element.NativeListFields);
        element.NativeListFields = new(new Dictionary<string, int>());
        Assert.Empty(element.NativeListFields!.Value);
        Assert.Empty(default(NativeListFieldValues));
        element.NativeListFields = null;
        Assert.Null(element.NativeListFields);
    }
}
