using Xunit;

namespace RvtIO.Tests;

public class ByteSearchTests
{
    [Fact]
    public void WordSearchesFindWhatTheFrameworkFinds()
    {
        var random = new Random(7);
        // Few distinct values, so that near misses and runs across the word boundaries are common.
        byte[] values = [0x00, 0x01, 0x21, 0x7F, 0x80, 0x81, 0xEC, 0xED, 0xF0, 0xF1, 0xFE, 0xFF];
        for (int round = 0; round < 40_000; round++)
        {
            var bytes = new byte[random.Next(0, 40)];
            int kinds = random.Next(1, values.Length + 1);
            for (int i = 0; i < bytes.Length; i++) bytes[i] = values[random.Next(kinds)];
            ReadOnlySpan<byte> data = bytes.AsSpan(random.Next(0, Math.Min(3, bytes.Length + 1)));
            byte a = values[random.Next(values.Length)], b = values[random.Next(values.Length)], c = values[random.Next(values.Length)];

            Assert.Equal(MemoryExtensions.IndexOf(data, a), ByteSearch.IndexOfWords(data, a));
            Assert.Equal(MemoryExtensions.IndexOfAny(data, a, b), ByteSearch.IndexOfAnyWords(data, a, b, b));
            Assert.Equal(MemoryExtensions.IndexOfAny(data, a, b, c), ByteSearch.IndexOfAnyWords(data, a, b, c));
            var (low, high) = a <= b ? (a, b) : (b, a);
            if (high - low < 0x80)
                Assert.Equal(MemoryExtensions.IndexOfAnyInRange(data, low, high), ByteSearch.IndexOfRangeWords(data, low, high));

            var pattern = new byte[random.Next(0, 11)];
            for (int i = 0; i < pattern.Length; i++) pattern[i] = values[random.Next(kinds)];
            if (pattern.Length > 0 && pattern.Length <= data.Length && random.Next(2) == 0)
                data.Slice(random.Next(data.Length - pattern.Length + 1), pattern.Length).CopyTo(pattern);
            Assert.Equal(MemoryExtensions.IndexOf(data, pattern), ByteSearch.IndexOfWords(data, pattern));
        }
    }
}
