using System.Globalization;
using RvtIO.Internal;
using Xunit;

namespace RvtIO.Tests;

public class ExactDecimalTests
{
    // The expected digits are those of the exact binary value, rounded half to even at the last place a decimal holds.
    [Theory]
    [InlineData(0.0, "0")]
    [InlineData(1.0, "1")]
    [InlineData(-2.5, "-2.5")]
    [InlineData(0.1, "0.1000000000000000055511151231")]
    [InlineData(-0.1, "-0.1000000000000000055511151231")]
    [InlineData(Math.PI, "3.1415926535897931159979634685")]
    [InlineData(141421.35623730952, "141421.35623730951920151710510")]
    [InlineData(2251799813685249.5, "2251799813685249.5")]
    [InlineData(1e28, "9999999999999999583119736832")]
    [InlineData(1e-28, "0.0000000000000000000000000001")]
    [InlineData(1e-29, "0")]
    [InlineData(double.Epsilon, "0")]
    public void KeepsEveryDigitADecimalHolds(double value, string expected) =>
        Assert.Equal(decimal.Parse(expected, CultureInfo.InvariantCulture), ExactDecimal.Exact(value));

    [Fact]
    public void ConvertsNegativeZeroToZero() => Assert.Equal(0m, ExactDecimal.Exact(-0.0));

    [Fact]
    public void KeepsNeighbouringDoublesApart()
    {
        for (double value = 0.7; value < 1000; value *= 1.37)
            Assert.True(ExactDecimal.Exact(value) < ExactDecimal.Exact(Math.BitIncrement(value)));
    }

    // Since .NET 11 the cast is exact, and the page has to cut the same faces with either.
    [Fact]
    public void EqualsTheCastOfTheRuntimesThatKeepEveryDigit()
    {
        if (Environment.Version.Major < 11) return;
        var random = new Random(7);
        for (int index = 0; index < 200_000; index++)
        {
            double value = (random.NextDouble() - 0.5) * Math.Pow(10, random.Next(-20, 29));
            Assert.Equal((decimal)value, ExactDecimal.Exact(value));
        }
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(-1e300)]
    [InlineData(8e28)]
    public void RefusesWhatADecimalCannotHold(double value) =>
        Assert.Throws<OverflowException>(() => ExactDecimal.Exact(value));
}
