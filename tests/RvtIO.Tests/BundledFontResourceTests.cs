using System.Security.Cryptography;
using Xunit;

namespace RvtIO.Tests;

public class BundledFontResourceTests
{
    private const string Prefix = "RvtIO.Fonts.";

    // SHA-256 of the files in liberation-fonts-ttf-2.1.5.tar.gz. The OFL reserves the font names, so a changed file
    // may not be shipped under them.
    private static readonly Dictionary<string, string> Upstream = new()
    {
        ["LiberationMono-Bold.ttf"] = "bd62a0672d0b9b6710b01df434c80ad54fa5f0835207eb7b17b7a761463067bb",
        ["LiberationMono-BoldItalic.ttf"] = "79451f3c09fe25116098853b7a2ca6e2436220ccc11af022979adbcf195be130",
        ["LiberationMono-Italic.ttf"] = "605c01c711b44480a7508d349dfbf3264e81fa43d69e61cfa7d10b86e764c4d1",
        ["LiberationMono-Regular.ttf"] = "f2b83c763e8afd21709333370bed4774337fae82267937e2b5aea7e2fbd922c1",
        ["LiberationSans-Bold.ttf"] = "788abee4c806d660e8aee46689dd8540cd4bb98da03dcc9d171ce3efd99a9173",
        ["LiberationSans-BoldItalic.ttf"] = "698da70fc191cc5f33ad4d6d3fe830fe4624b898ea2e3169955928b7c491f1ee",
        ["LiberationSans-Italic.ttf"] = "e5bae5c4cde31f22142753855f4f8fb86da6ff39955ed3c0a11248b0d16948b0",
        ["LiberationSans-Regular.ttf"] = "76d04c18ea243f426b7de1f3ad208e927008f961dc5945e5aad352d0dfde8ee8",
    };

    [Fact]
    public void Assembly_EmbedsTheUnmodifiedUpstreamFonts()
    {
        var assembly = typeof(RvtDocument).Assembly;
        var embedded = assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith(Prefix, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(Upstream.Keys.Select(file => Prefix + file).Order(StringComparer.Ordinal).ToArray(), embedded);
        foreach (var (file, hash) in Upstream)
        {
            using var stream = assembly.GetManifestResourceStream(Prefix + file)!;
            Assert.Equal(hash, Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant());
        }
    }
}
