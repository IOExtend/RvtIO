namespace RvtIO.Internal;

/// <summary>
/// Converts a double to the nearest decimal. The cast of the runtime rounds to 15 significant digits before .NET 11, which moves
/// the points of a predicate and lets the meshes of the same file depend on the runtime. The page is compiled ahead of time with
/// .NET 10 and has to keep the meshes it had on .NET 11; other hosts keep the cast, and so the meshes, of their own runtime.
/// </summary>
internal static class ExactDecimal
{
    private const int MaxScale = 28;
    private static readonly UInt128 MaxMantissa = (UInt128.One << 96) - 1;
    private static readonly UInt128[] PowersOfFive = CreatePowersOfFive();

    /// <summary>The coordinate a predicate compares: exact in the browser, the cast of the runtime elsewhere.</summary>
    /// <exception cref="OverflowException">The value is not finite or outside the range of a decimal.</exception>
    public static decimal From(double value) => OperatingSystem.IsBrowser() ? Exact(value) : (decimal)value;

    /// <exception cref="OverflowException">The value is not finite or outside the range of a decimal.</exception>
    internal static decimal Exact(double value)
    {
        long bits = BitConverter.DoubleToInt64Bits(value);
        int exponent = (int)(bits >> 52) & 0x7FF;
        if (exponent == 0) return 0; // a subnormal is far below the smallest decimal
        exponent -= 1075;
        if (exponent > 43) return (decimal)value; // throws: 2^96 and above, infinity and NaN
        ulong significand = ((ulong)bits & 0xF_FFFF_FFFF_FFFF) | 0x10_0000_0000_0000;

        // value = significand * 2^exponent = significand * 5^scale * 2^(exponent + scale) / 10^scale
        // The largest scale whose mantissa still fits: 10^28 is just over 2^93, and every 3.33 bits above that cost a digit.
        int scale = MaxScale;
        int magnitude = exponent + 53; // value < 2^magnitude
        if (magnitude > 2) scale = Math.Max(0, Math.Min(MaxScale, (96 - magnitude) * 1233 / 4096 + 1));
        UInt128 mantissa;
        while ((mantissa = Scaled(significand, exponent, scale)) > MaxMantissa) scale--;
        return new decimal((int)(uint)mantissa, (int)(uint)(mantissa >> 32), (int)(uint)(mantissa >> 64), value < 0, (byte)scale);
    }

    /// <summary>significand * 2^exponent * 10^scale, rounded half to even.</summary>
    private static UInt128 Scaled(ulong significand, int exponent, int scale)
    {
        UInt128 product = significand * PowersOfFive[scale]; // below 2^53 * 2^66
        int shift = exponent + scale;
        if (shift >= 0) return product << shift;
        shift = -shift;
        if (shift > 120) return 0;
        UInt128 quotient = product >> shift, rest = product - (quotient << shift), half = UInt128.One << (shift - 1);
        return rest > half || (rest == half && !UInt128.IsEvenInteger(quotient)) ? quotient + 1 : quotient;
    }

    private static UInt128[] CreatePowersOfFive()
    {
        var powers = new UInt128[MaxScale + 1];
        powers[0] = 1;
        for (int index = 1; index < powers.Length; index++) powers[index] = powers[index - 1] * 5;
        return powers;
    }
}
