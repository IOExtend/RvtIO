using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Pdf;
using RvtIO.Print;
using Xunit;

namespace RvtIO.Tests;

public class AnalyticalGraphicsTests
{
    [Fact]
    public void AnalyticalGRepKeepsTheColoredDisplaySegmentAndRejectsTruncation()
    {
        byte[] bytes = MemberBlock();
        uint size = BitConverter.ToUInt32(bytes, 8);
        var state = new ParsingState();
        state.ElemClassIdx[40] = 267;
        BlockParser.ReadCurveOnlyDisplayGraphics(state, 40, bytes, 0, size);

        var line = Assert.Single(state.AnalyticalMemberGraphics[40]);
        Assert.Equal(72, line.StyleId);
        Assert.Equal(new double[] { 1, 2, 0 }, line.Start);
        Assert.Equal(new double[] { 3, 2, 0 }, line.End);
        Assert.Null(GRepParserV2.ReadAnalyticalMemberGraphics(bytes[..^10], 0, size));
    }

    [Fact]
    public void ABlockWithNoFacesStillGivesTheMemberItsDisplayStrokes()
    {
        byte[] bytes = MemberBlock();
        var state = new ParsingState();
        state.ElemClassIdx[40] = 267;
        var job = new BlockParser.PendingGRep(bytes, 40, 0, BitConverter.ToUInt32(bytes, 8), IsFamilyCut: false);

        BlockParser.ApplyPendingGRep(state, job, null);

        Assert.Single(state.AnalyticalMemberGraphics[40]);
        Assert.Empty(state.GrepBlocks);
    }

    [Theory]
    [InlineData(false, 0, true)]
    [InlineData(false, (int)BuiltInCategory.OST_BeamAnalytical, false)]
    [InlineData(false, (int)BuiltInCategory.OST_BeamStartSegment, false)]
    [InlineData(true, 0, false)]
    [InlineData(null, 0, false)]
    public void SavedViewDrawsAClippedVectorStrokeWhenAnalyticalVisibilityAllowsIt(
        bool? analyticalExcluded, int hiddenCategory, bool expected)
    {
        const int memberId = 40, viewId = 41, styleId = 72;
        const int memberCategory = (int)BuiltInCategory.OST_BeamAnalytical;
        const int styleCategory = (int)BuiltInCategory.OST_BeamStartSegment;
        var view = new Element
        {
            Id = viewId, HasSavedOrthographicProjection = true,
            OrthographicDisplay = new(7, false, false, 0) { AnalyticalModelsExcluded = analyticalExcluded },
            ViewCrop = new(0, 0, 0, [1, 0, 0], [0, 1, 0], [0, 0, -1], 0, 0, 2, 3, true),
        };
        var info = new RevitFileInfo
        {
            Elements = { view, new Element { Id = memberId, CategoryId = memberCategory } },
            AnalyticalMemberGraphics = new Dictionary<int, IReadOnlyList<StyledModelLine>>
                { [memberId] = [new([1, 2, 0], [3, 2, 0], styleId)] },
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
                { [styleId] = (styleCategory, -1, 1, 1, 200, -3000010) },
            PenWidthTable = (new Dictionary<int, double[]> { [200] = [0.35 / 304.8] }, []),
            ViewHiddenCategories = new Dictionary<int, HashSet<int>> { [viewId] = [hiddenCategory] },
        };
        var page = new PdfDocument().AddPage(PdfPageSize.A4);
        var rect = ShadedViewport.Render(page, RvtDocument.FromInfo(info), view, 100, 100, 200);

        Assert.Equal(expected, rect.HasValue);
        Assert.Equal(expected, page.Content.Contains("0.7843 0 0 RG", StringComparison.Ordinal));
        if (expected)
        {
            Assert.Equal(103.048, rect!.Value.X + rect.Value.Width, 6);
            Assert.Contains("0.9921 w", page.Content);
            Assert.DoesNotContain(" Do", page.Content);
        }
    }

    [Fact]
    public void ShadedViewWithASavedSunAndNoFacesStillDrawsTheAnalyticalStrokesAsVectors()
    {
        const int memberId = 40, viewId = 41, styleId = 72;
        const int memberCategory = (int)BuiltInCategory.OST_BeamAnalytical;
        const int styleCategory = (int)BuiltInCategory.OST_BeamStartSegment;
        var view = new Element
        {
            Id = viewId, HasSavedOrthographicProjection = true,
            OrthographicModelBounds = new([0, 0, 0], [[1, 0, 0], [0, 1, 0], [0, 0, 1]],
                [5, -5, 5, -5, 5, -5], [true, true, true, true, true, true]),
            // Shaded, cast shadows on, sun behind the camera and 60° up: lit as a solid view would be.
            OrthographicDisplay = new(4, false, false, 0)
            {
                AnalyticalModelsExcluded = false,
                Lighting = new(1, 0, 100, 40, 700, 1, 0) { ViewRelativeSun = (Math.PI, Math.PI / 3) },
            },
            ViewCrop = new(0, 0, 0, [1, 0, 0], [0, 1, 0], [0, 0, -1], 0, 0, 2, 3, true),
        };
        var info = new RevitFileInfo
        {
            Elements = { view, new Element { Id = memberId, CategoryId = memberCategory } },
            AnalyticalMemberGraphics = new Dictionary<int, IReadOnlyList<StyledModelLine>>
                { [memberId] = [new([1, 2, 0], [3, 2, 0], styleId)] },
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
                { [styleId] = (styleCategory, -1, 1, 1, 200, -3000010) },
            PenWidthTable = (new Dictionary<int, double[]> { [200] = [0.35 / 304.8] }, []),
        };
        var page = new PdfDocument().AddPage(PdfPageSize.A4);

        var rect = ShadedViewport.Render(page, RvtDocument.FromInfo(info), view, 100, 100, 200);

        Assert.True(rect.HasValue);
        Assert.Contains("0.7843 0 0 RG", page.Content);
        Assert.DoesNotContain(" Do", page.Content);
    }

    private static byte[] MemberBlock()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(40u);
        writer.Write(0u);
        writer.Write(0u); // size, filled once both GLine records are written
        writer.Write((ushort)2007);
        Info(40, -1, 0x00088004);
        writer.Write(1);
        Pointer(3, 2009);
        for (int coordinate = 0; coordinate < 12; coordinate++) writer.Write(0d);
        writer.Write(0);
        writer.Write(0);

        Info(-1, -1, 0x00088004);
        writer.Write(2);
        Pointer(4, 1736);
        Pointer(5, 1736);
        Line(1, 71, 0x01088224, 0, 4);
        Line(2, 72, 0x01088004, 1, 3);

        uint size = (uint)stream.Position - 12;
        writer.Write(size);
        stream.Position = 8;
        writer.Write(size);
        return stream.ToArray();

        void Pointer(uint handle, ushort kind)
        {
            writer.Write(handle);
            writer.Write(kind);
        }

        void Info(int tag, int style, uint flags)
        {
            writer.Write(tag);
            writer.Write(0);
            writer.Write(style);
            writer.Write(flags);
        }

        void Line(int tag, int style, uint flags, double start, double end)
        {
            Info(tag, style, flags);
            foreach (double value in new[] { start, end, 0d, 2d, 0d, 1d, 0d, 0d }) writer.Write(value);
        }
    }
}
