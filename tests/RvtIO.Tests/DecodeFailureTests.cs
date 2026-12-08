using System.Reflection;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The decoders leave a field they cannot read by throwing. The object they throw is made for the throw: the browser
/// runtime adds the frames of every throw to the trace an object already carries, so one object thrown again and again makes
/// each throw dearer than the one before.</summary>
public class DecodeFailureTests
{
    [Theory]
    [InlineData(typeof(TfBlockDeserializer), "Fail")]
    [InlineData(typeof(GRepParserV2), "Stop")]
    public void TheFailureOfADecoder_IsANewObjectForEveryThrow(Type decoder, string property)
    {
        var failure = decoder.GetProperty(property, BindingFlags.Static | BindingFlags.NonPublic)!;
        var first = failure.GetValue(null);
        Assert.IsAssignableFrom<Exception>(first);
        Assert.NotSame(first, failure.GetValue(null));
    }
}
