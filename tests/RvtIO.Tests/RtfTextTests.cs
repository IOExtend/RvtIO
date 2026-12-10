using System.Text;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The RTF reader of the text notes (src/RvtIO/Parsing/RtfText): escaped bytes in Windows-1251 and UTF-8,
/// skipped destinations, control words and the declared font size.</summary>
public class RtfTextTests
{
    private static (string Text, double? FontSizePoints)? Parse(string rtf) =>
        RtfText.Parse(Encoding.ASCII.GetBytes(rtf), 0, Encoding.ASCII.GetByteCount(rtf));

    private static (string Text, double? FontSizePoints)? Parse(byte[] bytes) => RtfText.Parse(bytes, 0, bytes.Length);

    [Theory]
    [InlineData(@"{\rtf1\ansi\deff0{\fonttbl{\f0\fnil\fcharset0 Arial;}}\pard\qc\fs24 Text\par}", true)]
    [InlineData(@"{\rtf1\ansi\deff0{\fonttbl{\f0 Arial;}}\pard\fs24 Text\par}", true)]
    [InlineData(@"{\rtf1\ansi\deff0{\fonttbl{\f0\fnil\fcharset0 Arial;}}\pard\b0\i0\fs24 Text\par}", true)]
    [InlineData(@"{\rtf1\ansi\deff0{\fonttbl{\f0\fnil\fcharset0 Arial;}}\pard\b\fs24 Text\par}", false)]
    [InlineData(@"{\rtf1\ansi\deff0{\fonttbl{\f0\fnil\fcharset0 Arial;}}\pard\b1\fs24 Text\par}", false)]
    [InlineData(@"{\rtf1\ansi\deff0{\fonttbl{\f0\fnil\fcharset0 Arial;}}\pard\i\fs24 Text\par}", false)]
    [InlineData(@"{\rtf1\ansi\deff0{\fonttbl{\f0\fnil\fcharset0 Arial;}{\f1\fnil Times New Roman;}}\pard\fs24 Text\par}", false)]
    [InlineData(@"{\rtf1\ansi\deff0{\fonttbl{\f0\fnil\fcharset0 Segoe UI;}}\pard\fs24 Text\par}", false)]
    [InlineData(@"{\rtf1\ansi\deff0\pard\fs24 Text\par}", false)]
    [InlineData("plain text", false)]
    public void IsRegularArial_NeedsAnArialFontTableAndNoBoldOrItalicRun(string rtf, bool expected)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(rtf);

        Assert.Equal(expected, RtfText.IsRegularArial(bytes, 0, bytes.Length));
    }

    [Fact]
    public void Parse_DecodesEscapedCyrillicWithTheDeclaredCodePage()
    {
        var parsed = Parse(@"{\rtf1\ansi\ansicp1251{\fonttbl{\f0 Arial;}}\f0 \'cf\'f0\'e8\'e2\'e5\'f2}");

        Assert.NotNull(parsed);
        Assert.Equal("Привет", parsed!.Value.Text);
    }

    [Fact]
    public void Parse_DecodesRawUtf8Text()
    {
        byte[] head = Encoding.ASCII.GetBytes(@"{\rtf1\ansi\ansicp1251\f0 ");
        byte[] body = Encoding.UTF8.GetBytes("Привет}");
        var bytes = head.Concat(body).ToArray();

        var parsed = Parse(bytes);

        Assert.Equal("Привет", parsed?.Text);
    }

    [Fact]
    public void Parse_SkipsDestinationsAndKeepsParagraphs()
    {
        var parsed = Parse(@"{\rtf1{\fonttbl{\f0 Arial;}}{\colortbl;\red0\green0\blue0;}\f0 Hello\par World}");

        Assert.Equal("Hello\nWorld", parsed?.Text);
    }

    [Fact]
    public void Parse_ReadsTheFontSizeAndTabs()
    {
        var parsed = Parse(@"{\rtf1\fs24 one\tab two}");

        Assert.Equal("one\ttwo", parsed?.Text);
        Assert.Equal(12, parsed?.FontSizePoints);
    }

    [Theory]
    [InlineData(@"{\rtf1\ul Heading\ulnone\par}", "Heading", true)]
    [InlineData(@"{\rtf1{\ul Heading} body}", "Heading body", false)]
    [InlineData(@"{\rtf1\ul Heading\plain body}", "Headingbody", false)]
    public void Parse_ReportsUnderlineOnlyWhenTheVisibleTextSharesIt(string rtf, string text, bool underlined)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(rtf);
        var parsed = RtfText.Parse(bytes, 0, bytes.Length, out bool hasUnderline);
        Assert.Equal(text, parsed?.Text);
        Assert.Equal(underlined, hasUnderline);
    }

    [Theory]
    [InlineData(@"{\rtf1\i\fs19 NO SCALE\par}", "NO SCALE", true)]
    [InlineData(@"{\rtf1\i Note\i0\par}", "Note", true)]
    [InlineData(@"{\rtf1{\i Note} body}", "Note body", false)]
    [InlineData(@"{\rtf1\i Note\plain body}", "Notebody", false)]
    [InlineData(@"{\rtf1 body}", "body", false)]
    public void Parse_ReportsItalicOnlyWhenTheVisibleTextSharesIt(string rtf, string text, bool italic)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(rtf);
        var parsed = RtfText.Parse(bytes, 0, bytes.Length, out _, out bool slanted);
        Assert.Equal(text, parsed?.Text);
        Assert.Equal(italic, slanted);
    }

    [Fact]
    public void Parse_SkipsAGeneratorGroup()
    {
        var parsed = Parse(@"{\rtf1{\*\generator Riched20 10.0.19041}\f0 Text}");

        Assert.Equal("Text", parsed?.Text);
    }

    [Fact]
    public void Parse_DecodesTheStandardCodePageWord()
    {
        // The standard control word is \ansicpg (a byte of Windows-1252 here); \ansicp is Revit's own spelling.
        var parsed = Parse("{\\rtf1\\ansi\\ansicpg1252 \\'e9}");

        Assert.Equal("é", parsed?.Text);
    }

    [Fact]
    public void Parse_KeepsUnicodeCharactersOutOfTheCodePageBytes()
    {
        // \u1040 is Cyrillic A; the '?' is its fallback character and \'c1 is Cyrillic B in Windows-1251.
        var parsed = Parse("{\\rtf1\\ansi\\ansicpg1251\\uc1 \\u1040?\\'c1}");

        Assert.Equal("АБ", parsed?.Text);
    }

    [Fact]
    public void Parse_RespectsUc0AndSkipsNoFallbackCharacter()
    {
        var parsed = Parse("{\\rtf1\\ansi\\uc0 \\u1040B}");

        Assert.Equal("АB", parsed?.Text);
    }

    [Fact]
    public void Parse_DecodesEachCodePageRunWithItsOwnCodePage()
    {
        var parsed = Parse("{\\rtf1\\ansi\\ansicpg1251 \\'c0\\'c1\\ansicpg1252 \\'e9}");

        Assert.Equal("АБé", parsed?.Text);
    }

    [Fact]
    public void Parse_RestoresTheUcCountOfTheOuterGroup()
    {
        // The inner group sets uc0, so the B is text there; the outer group's uc1 applies again after it.
        var parsed = Parse("{\\rtf1\\ansi\\uc1 \\u1040?{\\uc0 \\u1041B}C}");

        Assert.Equal("АБBC", parsed?.Text);
    }

    [Fact]
    public void Parse_IgnoredGroupWithAsteriskPreservesCodePage()
    {
        var parsed = Parse("{\\rtf1\\ansi\\ansicpg1252 {\\*\\generator test;}\\'e9}");
        Assert.Equal("é", parsed?.Text);
    }

    [Fact]
    public void Parse_IgnoredGroupWithAsteriskPreservesUcCount()
    {
        var parsed = Parse("{\\rtf1\\ansi\\uc0{\\*\\generator test;}\\u1040B}");
        Assert.Equal("АB", parsed?.Text);
    }

    [Fact]
    public void Parse_ReturnsNullWhenTheBytesAreNotAnRtfString()
    {
        Assert.Null(Parse("plain text"));
        Assert.Null(Parse(@"{ not rtf }"));
    }
}
