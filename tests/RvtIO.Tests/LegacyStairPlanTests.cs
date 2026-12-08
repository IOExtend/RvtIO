using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Pdf;
using RvtIO.Print;
using Xunit;

namespace RvtIO.Tests;

public class LegacyStairPlanTests
{
    [Theory]
    [InlineData(42, true, false, false, false, true)]
    [InlineData(999, true, false, false, false, false)]
    [InlineData(42, false, false, false, false, false)]
    [InlineData(42, true, true, false, false, false)]
    [InlineData(42, true, false, false, true, true)]
    [InlineData(42, true, false, true, true, false)]
    public void ReadsOnlyReciprocallyOwnedStairSketchLines(int owner, bool validLines, bool duplicate,
        bool incompleteStair, bool incompleteSymbol, bool expected)
    {
        var state = new ParsingState();
        Record(3111, 42);
        Record(3122, 43);
        if (duplicate) Record(3122, 43);

        var plans = StairComponentSource.LegacyPlans(state);
        if (!expected)
        {
            Assert.Null(plans);
            return;
        }

        var pair = Assert.Single(plans!);
        Assert.Equal(42, pair.Key);
        Assert.Equal(10, pair.Value.Root.BaseLevelId);
        Assert.Equal(11, pair.Value.Root.TopLevelId);
        Assert.Equal(0.5, pair.Value.Root.RiserHeight);
        Assert.Equal(70, pair.Value.Root.SketchId);
        Assert.Equal(1.5, pair.Value.Symbol.FirstRiserElevation);
        Assert.Equal(new TfBlockDeserializer.LegacyStairAnnotation(true, "RISE", 1.0, 10.0, 11, 100), pair.Value.Root.Up);
        Assert.Equal(new TfBlockDeserializer.StairPlanLine[]
        {
            new(0, 0, 2, 0, 0),
            new(0, 0, 0, 2, 0),
            new(2, 0, 2, 2, 0),
        }, pair.Value.Symbol.Risers.Concat(pair.Value.Symbol.Boundaries));

        void Record(ushort cls, int id)
        {
            var data = Frame(cls, id, owner, validLines, incomplete: cls == 3111 ? incompleteStair : incompleteSymbol);
            StairComponentSource.RecordLegacyPlan(state, data, 0, (uint)(data.Length - 16), cls, (uint)id);
        }
    }

    [Theory]
    [InlineData(0, 1, false, false, "RISE")]
    [InlineData(1, 0, false, true, null)]
    [InlineData(1, 1, true, true, "RISE")]
    [InlineData(0, 0, false, null, null)]
    [InlineData(0, 1, false, false, "RISE", 0)]
    [InlineData(0, 0, false, null, null, 1)]
    public void ReadsIndependentArrowAndLabelFlags(int arrow, int label, bool moved, bool? expectedArrow, string? expectedText,
        int? downSwitch = null)
    {
        int downLabel = downSwitch ?? label;
        var frame = Frame(3111, 42, 42, true, arrow, label, moved, downLabel: downLabel);
        var root = TfBlockDeserializer.ReadLegacyStairRoot(frame, 0, (uint)(frame.Length - 16));

        Assert.NotNull(root);
        Assert.Equal(expectedArrow, root.Up?.Arrow);
        Assert.Equal(expectedText, root.Up?.Text);
        // A dragged label keeps its saved offset.
        Assert.Equal(moved ? 0.25 : 0.0, root.Up?.TextOffsetX ?? 0);
        // The way down has its own switch, text and offset.
        Assert.Equal(downLabel == 1 ? new TfBlockDeserializer.LegacyStairLabelText("DROP", 0, moved ? 0.5 : 0) : null,
            root.Down);
    }

    [Theory]
    [InlineData(null, "DROP")]
    [InlineData(BuiltInCategory.OST_StairsDownText, null)]
    [InlineData(BuiltInCategory.OST_StairsUpText, "DROP")]
    public void UpperPlanLabelsTheWayDownAtTheLastRiser(BuiltInCategory? hidden, string? printed)
    {
        const int levelId = 11, stairId = 42, viewId = 30;
        var level = new Element { Id = levelId, CategoryId = (int)BuiltInCategory.OST_Levels };
        level.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.LEVEL_ELEV, "Elevation", StorageType.Double, 10.0));
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [level, new Element { Id = viewId },
                new Element { Id = stairId, CategoryId = (int)BuiltInCategory.OST_Stairs }],
            UnshadedHiddenLineViews = new HashSet<int> { viewId },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [viewId] = ([4, 8, 0], [levelId, levelId, levelId]) },
            ViewHiddenCategories = hidden is { } category
                ? new Dictionary<int, HashSet<int>> { [viewId] = [(int)category] } : null,
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
                { [2] = ((int)BuiltInCategory.OST_StairsDownArrows, -1, 1, 1, 0x0000ff, -1) },
            LegacyStairPlans = new Dictionary<int, RevitFileInfo.LegacyStairPlan>
            {
                [stairId] = new(new(10, levelId, 43, 0.5, Down: new("DROP", 0.25, -0.5)),
                    new(stairId, [new(0, 1, 2, 1, 2), new(0, 7, 4, 7, 3)], [], null)),
            },
        });

        var content = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(document, levelId, viewId));

        Assert.Equal(new PlanPrinter.LegacyStairLabel((2.25 * 304.8, 6.5 * 304.8), "DROP", Down: true),
            Assert.Single(content.LegacyStairLabels!));
        var page = new PdfDocument().AddPage(PdfPageSize.A3);
        PlanPrinter.DrawContent(page, content, 100, 20, 20, document: document, planViewId: viewId,
            drawFallbackDimensions: false);
        Assert.Equal(printed != null, page.Content.Contains("(DROP) Tj", StringComparison.Ordinal));
        // The label takes the colour of the down arrows.
        Assert.Equal(printed != null, System.Text.RegularExpressions.Regex.IsMatch(page.Content, @"1 0 0 rg[^\n]*\n?[^\n]*\(DROP\) Tj"));
    }

    [Theory]
    [InlineData(11, false, true)]
    [InlineData(11, true, false)]
    [InlineData(10, false, false)]
    public void UpperHiddenLinePlanDrawsSavedStairEvenBelowItsViewDepth(int levelId, bool hidden, bool expected)
    {
        const int stairId = 42, viewId = 30;
        var level = new Element { Id = levelId, CategoryId = (int)BuiltInCategory.OST_Levels };
        level.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.LEVEL_ELEV, "Elevation", StorageType.Double, 30.0));
        var view = new Element { Id = viewId };
        view.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.VIEW_DISCIPLINE, "Discipline", StorageType.Integer, 8));
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [level, view, new Element { Id = stairId, CategoryId = (int)BuiltInCategory.OST_Stairs,
                BoundingBox = [0, 0, 0, 2, 2, 10] }],
            UnshadedHiddenLineViews = new HashSet<int> { viewId },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [viewId] = ([4, 8, 0], [levelId, levelId, levelId]) },
            ViewHiddenElements = hidden ? new Dictionary<int, HashSet<int>> { [viewId] = [stairId] } : null,
            LegacyStairPlans = new Dictionary<int, RevitFileInfo.LegacyStairPlan>
            {
                [stairId] = new(new(10, 11, 43, 0.5),
                    new(stairId, [new(0, 1, 2, 1, 2), new(0, 2, 2, 2, 3)], [], null)),
            },
        });

        var content = PlanPrinter.CollectLevel(document, levelId, viewId);
        if (!expected)
        {
            Assert.Null(content);
            return;
        }

        Assert.NotNull(content);
        Assert.Equal(2, content.LegacyStairLines!.Count);
        var page = new PdfDocument().AddPage(PdfPageSize.A3);
        PlanPrinter.DrawContent(page, content, 100, 20, 20, document: document, planViewId: viewId,
            drawFallbackDimensions: false);
        Assert.Equal(2, page.Content.Split("0.6667 0.6667 0.6667 RG\n", StringSplitOptions.None).Length - 1);
    }

    [Theory]
    [InlineData(4.0, 6, false, false, 1)]
    [InlineData(4.4, 6, true, true, 1)]
    [InlineData(5.0, 8, false, false, 1)]
    [InlineData(4.0, 6, false, false, 1.1)]
    [InlineData(4.0, 6, false, false, 1, 0.5)]
    public void LowerHiddenLinePlanSplitsSavedStairAtTheSelectedRiser(double cut, int course, bool hideAbove,
        bool hideArrow, double savedPitch, double dragged = 0)
    {
        const int levelId = 10, stairId = 42, viewId = 30;
        const int stair = (int)BuiltInCategory.OST_Stairs, above = (int)BuiltInCategory.OST_StairsOutlinesAboveCut;
        const int up = (int)BuiltInCategory.OST_StairsUpArrows;
        var level = new Element { Id = levelId, CategoryId = (int)BuiltInCategory.OST_Levels };
        level.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.LEVEL_ELEV, "Elevation", StorageType.Double, 0.0));
        var hiddenCategories = new HashSet<int>();
        if (hideAbove) hiddenCategories.Add(above);
        if (hideArrow) hiddenCategories.Add(up);
        var risers = Enumerable.Range(0, 11).Select(y => new TfBlockDeserializer.StairPlanLine(0, y, 4, y, 0))
            .Append(new(10, 10, 6, 10, 0)).ToArray();
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [level, new Element { Id = viewId }, new Element { Id = stairId, CategoryId = stair }],
            UnshadedHiddenLineViews = new HashSet<int> { viewId },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [viewId] = ([cut, 12, 0], [levelId, levelId, levelId]) },
            ViewHiddenCategories = new Dictionary<int, HashSet<int>> { [viewId] = hiddenCategories },
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
                { [2] = (above, -1, 1, 1, 0xff0000, 3) },
            PenWidthTable = (new Dictionary<int, double[]> { [100] = [0.5 / 304.8] }, []),
            LinePatterns = new Dictionary<int, (string, List<(double, int)>)> { [3] = ("Dash", [(6d / 864, 0), (4d / 864, 1)]) },
            LegacyStairPlans = new Dictionary<int, RevitFileInfo.LegacyStairPlan>
            {
                [stairId] = new(new(levelId, 11, 43, 0.5,
                    new(true, "RISE", savedPitch, 10, 11, TextOffsetX: dragged, TextOffsetY: -dragged), Down: new("DROP", 0, 0)),
                    new(stairId, risers,
                    [new(0, 0, 0, 10, 0), new(4, 0, 4, 10, 0)], 1.5)),
            },
        });

        var content = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(document, levelId, viewId));
        var lines = Assert.IsType<List<PlanPrinter.LegacyStairStroke>>(content.LegacyStairLines);
        Assert.Contains(new PlanPrinter.LegacyStairStroke((0, (course - 1.25) * 304.8),
            (4 * 304.8, (course + 1.25) * 304.8), stair), lines);
        Assert.Contains(new PlanPrinter.LegacyStairStroke((0, 0), (4 * 304.8, 0), stair), lines);
        Assert.Contains(new PlanPrinter.LegacyStairStroke((10 * 304.8, 10 * 304.8), (6 * 304.8, 10 * 304.8), above), lines);
        Assert.Contains(new PlanPrinter.LegacyStairStroke((0, (course - 1.25) * 304.8), (0, 10 * 304.8), above), lines);
        var arrows = lines.Where(stroke => stroke.CategoryId == up).ToArray();
        Assert.Equal(savedPitch == 1 ? 3 : 0, arrows.Length);
        if (savedPitch == 1)
        {
            Assert.Equal((2 * 304.8, (course - 1) * 304.8), arrows[0].To);
            Assert.Equal((2 * 304.8, 0), arrows[0].From);
        }
        // A dragged label moves by its saved offset; the arrow stays on the stair.
        Assert.Equal(new PlanPrinter.LegacyStairLabel(((2 + dragged) * 304.8, -dragged * 304.8), "RISE"),
            Assert.Single(content.LegacyStairLabels!));

        var page = new PdfDocument().AddPage(PdfPageSize.A3);
        PlanPrinter.DrawContent(page, content, 100, 20, 20, document: document, planViewId: viewId,
            drawFallbackDimensions: false);
        Assert.Equal(!hideAbove, System.Text.RegularExpressions.Regex.IsMatch(page.Content, @"\[[\d. ]+\] [\d.]+ d\n"));
        Assert.Equal(!hideAbove, page.Content.Contains("1.4173 w\n0 G\n0 0 1 RG\n", StringComparison.Ordinal));
        Assert.Contains("(RISE) Tj", page.Content);
        if (hideArrow) hiddenCategories.Remove(up);
        else hiddenCategories.Add(up);
        var toggled = new PdfDocument().AddPage(PdfPageSize.A3);
        PlanPrinter.DrawContent(toggled, content, 100, 20, 20, document: document, planViewId: viewId,
            drawFallbackDimensions: false);
        Assert.Contains("(RISE) Tj", toggled.Content);
        int delta = toggled.Content.Split(" l S\n", StringSplitOptions.None).Length
            - page.Content.Split(" l S\n", StringSplitOptions.None).Length;
        Assert.Equal(hideArrow ? arrows.Length : -arrows.Length, delta);
        hiddenCategories.Add((int)BuiltInCategory.OST_StairsUpText);
        var unlabelled = new PdfDocument().AddPage(PdfPageSize.A3);
        PlanPrinter.DrawContent(unlabelled, content, 100, 20, 20, document: document, planViewId: viewId,
            drawFallbackDimensions: false);
        Assert.DoesNotContain("(RISE) Tj", unlabelled.Content);
    }

    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void LowerPlanSetsTheUpLabelInTheTextOfItsStairType(bool opaque)
    {
        var font = PdfFonts.TryFind(out _) ?? throw new SkipException("No TrueType font was found on this machine.");
        const int levelId = 10, stairId = 42, typeId = 44, viewId = 30;
        const double capHeight = 3d / 32 / 12;
        var level = new Element { Id = levelId, CategoryId = (int)BuiltInCategory.OST_Levels };
        level.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.LEVEL_ELEV, "Elevation", StorageType.Double, 0.0));
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [level, new Element { Id = viewId },
                new Element { Id = stairId, CategoryId = (int)BuiltInCategory.OST_Stairs, TypeId = typeId }],
            UnshadedHiddenLineViews = new HashSet<int> { viewId },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [viewId] = ([4, 12, 0], [levelId, levelId, levelId]) },
            LegacyStairPlans = new Dictionary<int, RevitFileInfo.LegacyStairPlan>
            {
                [stairId] = new(new(levelId, 11, 43, 0.5, new(false, "RISE", 1, 10, 11)), new(stairId,
                    Enumerable.Range(0, 11).Select(y => new TfBlockDeserializer.StairPlanLine(0, y, 4, y, 0)).ToArray(),
                    [new(0, 0, 0, 10, 0), new(4, 0, 4, 10, 0)], 1.5)),
            },
            LegacyStairTextStyles = new Dictionary<int, (double, bool)> { [typeId] = (capHeight, opaque) },
        });

        var content = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(document, levelId, viewId));

        Assert.Equal(new PlanPrinter.LegacyStairLabel((2 * 304.8, 0), "RISE", capHeight, opaque),
            Assert.Single(content.LegacyStairLabels!));
        var page = new PdfDocument { Font = font }.AddPage(PdfPageSize.A3);
        PlanPrinter.DrawContent(page, content, 100, 20, 20, document: document, planViewId: viewId,
            drawFallbackDimensions: false);
        string encoded = string.Concat("RISE".Select(c => font.GlyphOf(c).ToString("X4", System.Globalization.CultureInfo.InvariantCulture)));
        var text = System.Text.RegularExpressions.Regex.Match(page.Content, $@"(\S+) Tf [^\n]*<{encoded}> Tj");
        Assert.True(text.Success);
        Assert.Equal(SheetComposer.SymbolLabelTextSize(font, 0, capHeight) * 72 / 25.4,
            double.Parse(text.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), 3);
        Assert.Equal(opaque, page.Content.Contains(" re f\n", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(50)]
    [InlineData(100)]
    public void StairBreakSymbolHasConstantPaperDimensions(double scale)
    {
        var cut = new PlanPrinter.LegacyStairStroke((0, 0), (1600, 0), (int)BuiltInCategory.OST_Stairs, true);

        var strokes = PlanPrinter.StairBreakStrokes(cut, scale).ToArray();

        Assert.Equal(5, strokes.Length);
        Assert.Equal(cut.From, strokes[0].From);
        Assert.Equal(cut.To, strokes[^1].To);
        double points = 72 / 25.4 / scale;
        Assert.Equal(3.6, (800 - strokes[0].To.X) * points, 7);
        Assert.Equal(4.5, strokes[2].From.Y * points, 7);
        Assert.Equal(-4.5, strokes[2].To.Y * points, 7);
        Assert.Single(PlanPrinter.StairBreakStrokes(cut with { BreakSymbol = false }, scale));
    }

    [Theory]
    [InlineData(50, true, 2671.813, 2569.227)]
    [InlineData(100, true, 2723.106, 2517.934)]
    [InlineData(100, false, 2620.520, 2620.520)]
    public void SplitsRiserAtEveryIntersectionWithThePrintedBreak(double scale, bool zigzag,
        double first, double last)
    {
        const int solid = (int)BuiltInCategory.OST_Stairs;
        const int dashed = (int)BuiltInCategory.OST_StairsOutlinesAboveCut;
        var cut = new PlanPrinter.LegacyStairStroke((3433.020, 5484.852), (1808.020, 4767.026), solid, zigzag);
        var flight = new PlanPrinter.LegacyStairCover(0.4795, (3433.020, 7525.939), (1808.020, 7525.939),
            cut.From, cut.To, cut);
        var riser = new PlanPrinter.LegacyStairStroke((3433.020, 5125.939), (1808.020, 5125.939), solid)
            { RiserCover = flight };

        var spans = PlanPrinter.LegacyStairEdges([riser], scale).ToArray();

        Assert.Equal(zigzag ? new[] { dashed, solid, dashed, solid } : new[] { dashed, solid },
            spans.Select(edge => edge.CategoryId));
        Assert.Equal(riser.From, (spans[0].X1, spans[0].Y1));
        Assert.Equal(riser.To, (spans[^1].X2, spans[^1].Y2));
        Assert.InRange(spans[0].X2, first - 0.002, first + 0.002);
        Assert.InRange(spans[^1].X1, last - 0.002, last + 0.002);
        if (zigzag) Assert.InRange(spans[1].X2, 2620.518, 2620.522);
    }

    [Fact]
    public void LowerPlanLetsTheFirstFlightOfATurningStairCoverTheFloor()
    {
        const int levelId = 10, stairId = 42, viewId = 30, typeId = 44;
        var level = new Element { Id = levelId, CategoryId = (int)BuiltInCategory.OST_Levels };
        level.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.LEVEL_ELEV, "Elevation", StorageType.Double, 0d));
        var type = new Element { Id = typeId };
        foreach (var (id, storage, value) in new (BuiltInParameter, StorageType, object)[]
        {
            (BuiltInParameter.STAIRS_ATTR_LEFT_SIDE_STRINGER, StorageType.Integer, 1),
            (BuiltInParameter.STAIRS_ATTR_RIGHT_SIDE_STRINGER, StorageType.Integer, 1),
            (BuiltInParameter.STAIRS_ATTR_STRINGER_OFFSET, StorageType.Double, 0d),
            (BuiltInParameter.STAIRS_ATTR_STRINGER_THICKNESS, StorageType.Double, 0.25),
        })
            type.Parameters.Add(BipHelpers.MakeBipParam((int)id, id.ToString(), storage, value));
        var risers = Enumerable.Range(0, 11).Select(y => new TfBlockDeserializer.StairPlanLine(0, y, 4, y, 0)).ToArray();
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [level, new Element { Id = viewId }, type,
                new Element { Id = stairId, TypeId = typeId, CategoryId = (int)BuiltInCategory.OST_Stairs }],
            UnshadedHiddenLineViews = new HashSet<int> { viewId },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [viewId] = ([4, 12, 0], [levelId, levelId, levelId]) },
            LegacyStairPlans = new Dictionary<int, RevitFileInfo.LegacyStairPlan>
            {
                // The side lines of the upper flight leave the two sides of the first one.
                [stairId] = new(new(levelId, 11, 43, 0.5), new(stairId, risers,
                    [new(0, 0, 0, 10, 0), new(4, 0, 4, 10, 0), new(0, 10, -6, 10, 0)], 1.5)),
            },
        });

        var content = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(document, levelId, viewId));

        var cover = Assert.Single(content.LegacyStairCovers!);
        Assert.Equal(-0.25 * 304.8, cover.LeftFoot.X, 7);
        Assert.Equal(4.25 * 304.8, cover.RightFoot.X, 7);
    }

    [Theory]
    [InlineData(1, 1, false, 0)]
    [InlineData(1, 1, true, 0)]
    [InlineData(1, 1, false, 2)]
    [InlineData(1, 0, false, 0)]
    [InlineData(0, 0, false, 0)]
    public void LowerPlanUsesTheSavedStringersBreakAndAttachedRails(
        int leftSide, int rightSide, bool hideRail, double floorHeight)
    {
        const int levelId = 10, stairId = 42, viewId = 30, typeId = 44, railId = 70, symbolId = 71;
        const int railOutline = (int)BuiltInCategory.OST_StairsRailingRail;
        const int railAbove = (int)BuiltInCategory.OST_StairsRailingAboveCut;
        bool drawsStringers = leftSide == 1 && rightSide == 1;
        bool noStringers = leftSide == 0 && rightSide == 0;
        var level = new Element { Id = levelId, CategoryId = (int)BuiltInCategory.OST_Levels };
        level.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.LEVEL_ELEV, "Elevation", StorageType.Double, 0d));
        var stair = new Element { Id = stairId, TypeId = typeId, CategoryId = (int)BuiltInCategory.OST_Stairs };
        var type = new Element { Id = typeId };
        Set(BuiltInParameter.STAIRS_ATTR_LEFT_SIDE_STRINGER, StorageType.Integer, leftSide);
        Set(BuiltInParameter.STAIRS_ATTR_RIGHT_SIDE_STRINGER, StorageType.Integer, rightSide);
        Set(BuiltInParameter.STAIRS_ATTR_STRINGER_OFFSET, StorageType.Double, 0d);
        Set(BuiltInParameter.STAIRS_ATTR_STRINGER_THICKNESS, StorageType.Double, 0.25);
        Set(BuiltInParameter.STAIRS_ATTR_BREAK_SYM_IN_CUTLINE, StorageType.Integer, 1);
        var view = new Element { Id = viewId, ViewCrop = new(0, 0, 0, [1, 0, 0], [0, 1, 0], [0, 0, -1], -10, -10, 10, 20, false) };
        view.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.VIEW_DISCIPLINE, "Discipline", StorageType.Integer, 1));
        var floor = new Element
        {
            Id = 80, CategoryId = (int)BuiltInCategory.OST_Floors,
            Geometry = new GeometryData
            {
                Faces =
                [
                    new()
                    {
                        PlaneSurface = true, Normal = [0, 0, 1],
                        OuterVertices = [[-2, -2, floorHeight], [8, -2, floorHeight], [8, 8, floorHeight], [-2, 8, floorHeight]],
                        ModelPattern = new(81, [0, 0, floorHeight], [1, 0, 0], [0, 1, 0]),
                    },
                ],
            },
        };
        var rail = new Element
        {
            Id = railId, CategoryId = (int)BuiltInCategory.OST_StairsRailing,
            SerializedRailingStairHostId = stairId, SerializedBaseRailingSymbolId = symbolId,
            Geometry = new GeometryData
            {
                Instances =
                [
                    new() { SymbolId = symbolId, Transform = [1, 0, 0, 0, 1, 0, 0, 0, 1, -0.2, 0, 12] },
                    new() { SymbolId = symbolId, Transform = [1, 0, 0, 0, 1, 0, 0, 0, 1, -0.2, 0, 0] },
                ],
            },
        };
        var risers = Enumerable.Range(0, 11).Select(y => new TfBlockDeserializer.StairPlanLine(0, y, 4, y, 0))
            .Append(new(0, 16, 4, 16, 0)).ToArray();
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [level, view, stair, type, rail, floor],
            UnshadedHiddenLineViews = new HashSet<int> { viewId },
            OpaqueViewsWithSurfacePatterns = new HashSet<int> { viewId },
            FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
                { [81] = ("Floor", [new(0, 0, 0, 0, 1, [], Target: 1, Orientation: 0)]) },
            ViewHiddenElements = hideRail ? new Dictionary<int, HashSet<int>> { [viewId] = [railId] } : null,
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [viewId] = ([4, 12, 0], [levelId, levelId, levelId]) },
            LegacyStairPlans = new Dictionary<int, RevitFileInfo.LegacyStairPlan>
            {
                [stairId] = new(new(levelId, 11, 43, 0.5), new(stairId, risers,
                    [new(0, 0, 0, 10, 0), new(0, 10, 0, 16, 0), new(4, 0, 4, 10, 0), new(4, 10, 4, 16, 0)], 1.5)),
            },
            LegacyRailingPlans = new Dictionary<int, TfBlockDeserializer.SavedRailingPlanLoop[]>
                { [railId] = [.. Band(0, 0.1), .. Band(0.025, 0.075), .. Band(0.025, 0.075)] },
        });

        var content = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(document, levelId, viewId));
        var strokes = Assert.IsType<List<PlanPrinter.LegacyStairStroke>>(content.LegacyStairLines);
        var cut = Assert.Single(strokes, line => line.BreakSymbol);
        double skew = drawsStringers ? 1.25 * 4 / 4.5 : 1.25;
        Assert.Equal((6 - skew) * 304.8, cut.From.Y, 7);
        Assert.Equal((6 + skew) * 304.8, cut.To.Y, 7);
        Assert.Equal(drawsStringers, strokes.Any(line => line.CategoryId == (int)BuiltInCategory.OST_StairsSupports
            && Math.Abs(line.To.X + 0.25 * 304.8) < 1e-7 && Math.Abs(line.To.Y - 4.75 * 304.8) < 1e-7));
        Assert.Equal(drawsStringers, strokes.Any(line => line.CategoryId == (int)BuiltInCategory.OST_StairsSupportsAboveCut
            && line.From == (4.25 * 304.8, 10 * 304.8) && line.To == (4.25 * 304.8, 16 * 304.8)));
        bool drawsRail = (drawsStringers || noStringers) && !hideRail;
        Assert.Equal(drawsRail ? 4 : 0, strokes.Count(line => line.CategoryId == railOutline));
        Assert.Equal(drawsRail ? 6 : 0, strokes.Count(line => line.CategoryId == railAbove));
        if (drawsStringers && drawsRail)
        {
            var edge = Assert.Single(strokes, line => line.CategoryId == railOutline
                && line.From == (-0.2 * 304.8, 0) && Math.Abs(line.From.X - line.To.X) < 1e-7);
            Assert.Equal((6 - 1.1 * skew) * 304.8, edge.To.Y, 7);
        }
        var page = new PdfDocument().AddPage(PdfPageSize.A3);
        content = content with
        {
            RoomPatterns = [([(-600, -600), (2400, -600), (2400, 2400), (-600, 2400)],
                [new(0, 0, 0, 0, 0.02, [0.02, 0.02])], floorHeight)],
        };
        PlanPrinter.DrawContent(page, content, 100, 20, 20, document: document,
            planViewId: viewId, planLevelId: levelId, drawFallbackDimensions: false);
        int clips = page.Content.Split("W* n\n", StringSplitOptions.None).Length - 1;
        Assert.Equal((drawsStringers || noStringers) && floorHeight == 0 ? 3 : 1, clips);
        if (drawsStringers || noStringers)
        {
            var cover = Assert.Single(content.LegacyStairCovers!);
            var ring = cover.Ring(100);
            Assert.Equal(drawsStringers ? 10 : 8, ring.Length);
            Assert.Equal(drawsStringers ? -0.25 * 304.8 : 0, ring[0].X, 7);
            Assert.Contains(PlanPrinter.StairBreakStrokes(cut, 100).ElementAt(2).From, ring);
        }
        else Assert.Null(content.LegacyStairCovers);

        void Set(BuiltInParameter id, StorageType storage, object value) =>
            type.Parameters.Add(BipHelpers.MakeBipParam((int)id, id.ToString(), storage, value));
        static TfBlockDeserializer.SavedRailingPlanLoop[] Band(double left, double right) =>
        [
            new([new(left, 0, left, 10, 0)], [1.5, 6.5]),
            new([new(left, 0, right, 0, 0), new(right, 0, right, 10, 0), new(right, 10, left, 10, 0)],
                [1.5, 1.5, 1.5, 6.5, 6.5, 6.5]),
        ];
    }

    [Theory]
    [InlineData(1.25, false, 70, 4.4)]
    [InlineData(3.25, false, 70, 5.5)]
    [InlineData(7.0, true, 70, 5.0)]
    [InlineData(1.25, false, 71, null)]
    public void LowerPlanUsesTheOwnedSketchAxisAndItsOwnPitch(double axisX, bool returning, int axisOwner, double? tipY)
    {
        const int levelId = 10, stairId = 42, viewId = 30, sketchId = 70, axisId = 100;
        var level = new Element { Id = levelId, CategoryId = (int)BuiltInCategory.OST_Levels };
        level.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.LEVEL_ELEV, "Elevation", StorageType.Double, 0.0));
        double startY = returning ? 10 : 0, endY = returning ? 5 : 10;
        double pitch = returning ? 1.25 : 1.1;
        var axis = new Element
        {
            Id = axisId,
            CategoryId = (int)BuiltInCategory.OST_StairsSketchRunLines,
            SerializedOwningElementId = axisOwner,
            Location = new LocationCurve { StartPoint = [axisX, startY, 0], EndPoint = [axisX, endY, 0] },
        };
        var risers = Enumerable.Range(0, 11).Select(y => new TfBlockDeserializer.StairPlanLine(0, y, 4, y, 0))
            .Concat([new(10, 10, 6, 10, 0), new(10, 8.75, 6, 8.75, 0), new(10, 7.5, 6, 7.5, 0)]).ToArray();
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [level, new Element { Id = viewId }, axis,
                new Element { Id = stairId, CategoryId = (int)BuiltInCategory.OST_Stairs }],
            UnshadedHiddenLineViews = new HashSet<int> { viewId },
            PlanViewRanges = new Dictionary<int, (double[], int[])> { [viewId] = ([4, 12, 0], [levelId, levelId, levelId]) },
            LegacyStairPlans = new Dictionary<int, RevitFileInfo.LegacyStairPlan>
            {
                [stairId] = new(new(levelId, 11, 43, 0.5,
                    new(true, null, pitch, Math.Abs(endY - startY), returning ? 2 : 11, axisId), sketchId),
                    new(stairId, risers, [new(0, 0, 0, 10, 0), new(4, 0, 4, 10, 0)], 1.5)),
            },
        });

        var content = Assert.IsType<PlanPrinter.PlanContent>(PlanPrinter.CollectLevel(document, levelId, viewId));
        var arrows = content.LegacyStairLines!.Where(stroke => stroke.CategoryId == (int)BuiltInCategory.OST_StairsUpArrows).ToArray();
        if (tipY is double tip)
        {
            Assert.Equal(3, arrows.Length);
            Assert.Equal((axisX * 304.8, startY * 304.8), arrows[0].From);
            Assert.Equal(axisX * 304.8, arrows[0].To.X, 7);
            Assert.Equal(tip * 304.8, arrows[0].To.Y, 7);
        }
        else Assert.Empty(arrows);
    }

    private static byte[] Frame(ushort cls, int id, int owner, bool validLines, int arrow = 1, int label = 1,
        bool moved = false, bool incomplete = false, int downLabel = 1)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        const ushort line = 1736;
        writer.Write(id);
        writer.Write(0u);
        writer.Write(0u);
        writer.Write(cls);
        foreach (var field in TfBlockDeserializer.SerializationFields(cls)!)
        {
            switch (field.Name)
            {
                case "m_id": writer.Write(id); break;
                case "m_docAccess": writer.Write(1u); break;
                case "m_bottomId": writer.Write(10); break;
                case "m_topId": writer.Write(11); break;
                case "m_sketchId": writer.Write(70); break;
                case "m_riserHeight": writer.Write(0.5); break;
                case "m_upOffset":
                    writer.Write(moved ? 0.25 : 0.0);
                    writer.Write(0.0);
                    writer.Write(0.0);
                    break;
                case "m_downOffset":
                    writer.Write(0.0);
                    writer.Write(moved ? 0.5 : 0.0);
                    writer.Write(0.0);
                    break;
                case "m_pParamValueSetInt" when cls == 3111: Pointer(2889); break;
                case "m_pParamValueSetAString" when cls == 3111: Pointer(2886); break;
                case "m_runBdryMap":
                    writer.Write(1u);
                    writer.Write(1.0);
                    writer.Write(10.0);
                    writer.Write(100); writer.Write(101); writer.Write(102);
                    writer.Write(11u);
                    for (int i = 0; i < 11; i++) writer.Write(110 + i);
                    writer.Write(0u); writer.Write(0u);
                    break;
                case "m_stairsSymbolId": writer.Write(43); break;
                case "m_stairsId": writer.Write(owner); break;
                case "m_stairsIncomplete": writer.Write(incomplete); break;
                case "m_orderedRisers":
                    writer.Write(1u);
                    foreach (var child in TfBlockDeserializer.SerializationFields(2241)!)
                        if (child.Name == "m_pRiserCurve") Pointer(); else Zero(child);
                    break;
                case "m_leftBoundaryGRepCurves":
                case "m_rightBoundaryGRepCurves":
                    writer.Write(1u);
                    Pointer();
                    break;
                case "m_leftBoundaryGRepHeights":
                case "m_rightBoundaryGRepHeights":
                    writer.Write(2u);
                    writer.Write(1.5);
                    writer.Write(2.5);
                    break;
                default: Zero(field); break;
            }
        }
        if (cls == 3111)
        {
            writer.Write(3u);
            writer.Write((int)BuiltInParameter.STAIRS_INST_UP_ARROW_ON); writer.Write(arrow);
            writer.Write((int)BuiltInParameter.STAIRS_INST_UP_LABEL_ON); writer.Write(label);
            writer.Write((int)BuiltInParameter.STAIRS_INST_DOWN_LABEL_ON); writer.Write(downLabel);
            writer.Write(2u);
            foreach (var (id2, value) in new[] { (BuiltInParameter.STAIRS_INST_UP_LABEL_TEXT, "RISE"),
                (BuiltInParameter.STAIRS_INST_DOWN_LABEL_TEXT, "DROP") })
            {
                writer.Write((int)id2);
                writer.Write(4u);
                writer.Write(System.Text.Encoding.Unicode.GetBytes(value));
            }
        }
        else
            for (int i = 1; i <= 3; i++)
            {
                writer.Write(new byte[16]); // GInfo
                writer.Write(0.0); writer.Write(validLines ? 2.0 : 0.0);
                writer.Write(i == 3 ? 2.0 : 0.0); writer.Write(0.0); writer.Write(0.0);
                writer.Write(i == 1 ? 1.0 : 0.0); writer.Write(i == 1 ? 0.0 : 1.0); writer.Write(0.0);
            }
        writer.Write(0u);
        byte[] data = stream.ToArray();
        byte[] size = BitConverter.GetBytes((uint)(data.Length - 16));
        size.CopyTo(data, 8);
        size.CopyTo(data, data.Length - 4);
        return data;

        void Pointer(ushort tag = line)
        {
            writer.Write(uint.MaxValue);
            writer.Write(tag);
        }

        void Zero(TfBlockDeserializer.TfField field)
        {
            if (field.Mods >> 4 is 5 or 6) { writer.Write(0u); return; }
            if (field.Type == 14)
            {
                if (field is { Ref: not null and not 20, Mods: 0 })
                    foreach (var child in TfBlockDeserializer.SerializationFields(field.Ref.Value)!) Zero(child);
                else writer.Write(0u);
                return;
            }
            int width = field.Type switch { 1 or 2 or 3 => 1, 4 or 5 or 6 => 4, 7 or 10 or 13 => 8, 9 => 16,
                _ => throw new InvalidOperationException() };
            writer.Write(new byte[width * (field.Mods == 16 ? field.Cnt!.Value : 1)]);
        }
    }
}
