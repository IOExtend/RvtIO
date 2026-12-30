using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Pdf;
using RvtIO.Print;
using Xunit;
using static RvtIO.Parsing.WideBlockWalker;

namespace RvtIO.Tests;

public class GraphicalColumnScheduleTests
{
    [Theory]
    [InlineData(701, 701)]
    [InlineData(-1, 0)]
    public void ViewReadsTheFontAndStyleForEachTextRole(long titleFont, int expectedTitleFont)
    {
        const string view = "DBViewGraphSchedColumn";
        const string position = "GridIntPnt";
        var walk = new Walk { Exact = true };
        AddInteger(view, "m_visLevelIds#", 1);
        AddInteger(view, "m_visLevelIds@0", 100);
        AddInteger(view, "m_hiddenLevelIds#", 0);
        AddInteger(view, "m_visGridIntPntArr#", 1);
        AddInteger(view, "m_columnsPerRow", 1);
        AddInteger(view, "m_groupSimilar", 0);
        AddInteger(view, "m_groupInfoArr#", 0);
        Add(view, "m_widthScale@0", 1d);
        Add(view, "m_widthScale@1", 1d);
        Add(view, "m_widthScale@2", 1d);
        Add("DBView", "m_scale", 0.01);
        foreach (string field in new[] { "m_meshWidth", "m_sideWidth", "m_heightAbove", "m_heightBelow",
            "m_heightBetween", "m_titleHeight", "m_titleHeightLast" })
            Add(view, field, 0.1);
        Add(position, "m_offset0", 0d);
        Add(position, "m_offset1", 0d);
        AddInteger(position, "m_grid0Id", -1);
        AddInteger(position, "m_grid1Id", -1);
        AddInteger(position, "m_columnIdArr#", 1);
        AddInteger(position, "m_columnIdArr@0", 200);
        Add("GCSTextInfo", "m_height", 0.003);
        Add("GCSTextInfo", "m_height", 0.004);
        Add("GCSTextInfo", "m_height", 0.005);
        AddStyle(0, 21, titleFont, true, true);
        AddStyle(1, 22, 702, true, false);
        AddStyle(2, 23, 703, false, false);
        Assert.Equal(0, GraphicalColumnScheduleReader.ReadView(walk)?.DetailLevel);
        walk.RootPointers = new() { ["all:Element.m_pParamValueSetInt"] = 5 };
        AddInteger("ParamValueInt", "m_paramId", -1005163, 5);
        AddInteger("ParamValueInt", "m_value", 2, 5);
        AddInteger("ParamValueInt", "m_paramId", (long)BuiltInParameter.VIEW_DETAIL_LEVEL, 5);
        AddInteger("ParamValueInt", "m_value", 3, 5);

        var schedule = Assert.IsType<GraphicalColumnSchedule>(GraphicalColumnScheduleReader.ReadView(walk));
        Assert.Equal(3, schedule.DetailLevel);
        Assert.Equal(new(0.005, true, expectedTitleFont, true), schedule.TitleText);
        Assert.Equal(new(0.003, true, 702), schedule.LevelText);
        Assert.Equal(new(0.004, false, 703), schedule.LocationText);

        void Add(string declaring, string field, double value) =>
            walk.Captures.Add(new($"all:{declaring}.{field}", CaptureKind.Real, 0, value, null, true, -1, declaring, field));

        void AddInteger(string declaring, string field, long value, int queue = -1) =>
            walk.Captures.Add(new($"all:{declaring}.{field}", CaptureKind.Integer, value, 0, null, queue < 0, queue, declaring, field));

        void AddStyle(int index, int queue, long font, bool bold, bool italic)
        {
            walk.Captures.Add(new($"all:{view}.m_aoAttrs@{index}", CaptureKind.PointerClass, 625, 0, null,
                true, -1, view, "m_aoAttrs", QueuePosition: queue));
            AddInteger("LineAndTextAttr", "m_fontId", font, queue);
            AddInteger("LineAndTextAttr", "m_bBold", bold ? 1 : 0, queue);
            AddInteger("LineAndTextAttr", "m_bItalic", italic ? 1 : 0, queue);
        }
    }

    [Theory]
    [InlineData(2, 4, 0, true)]
    [InlineData(4, 2, 0, false)]
    [InlineData(2, 4, 1, false)]
    public void PlacementReadsOnlyOrderedUnrotatedRows(int first, int last, int orientation, bool supported)
    {
        var walk = new Walk { Exact = true };
        walk.Captures.AddRange([
            Integer("Viewport.m_dbViewId", 50),
            Integer("Viewport.m_viewportOrientation", orientation),
            Integer("GCSViewport.m_rowsFrom", first),
            Integer("GCSViewport.m_rowsThru", last),
            new("all:Viewport.m_offset@0", CaptureKind.Real, 0, 1, null, true, -1, "Viewport", "m_offset"),
            new("all:Viewport.m_offset@1", CaptureKind.Real, 0, 2, null, true, -1, "Viewport", "m_offset"),
            new("all:Viewport.m_offset@2", CaptureKind.Real, 0, 0, null, true, -1, "Viewport", "m_offset"),
        ]);
        var placement = GraphicalColumnScheduleReader.ReadPlacement(walk);
        Assert.Equal(supported, placement != null);
        if (placement != null)
        {
            Assert.Equal(50, placement.ViewId);
            Assert.Equal(first, placement.FirstRow);
            Assert.Equal(last, placement.LastRow);
            Assert.Equal(new double[] { 1, 2, 0 }, placement.Offset);
        }

        static Capture Integer(string key, int value) =>
            new("all:" + key, CaptureKind.Integer, value, 0, null, true, -1, key[..key.IndexOf('.')], key[(key.IndexOf('.') + 1)..]);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(false, true, true)]
    public void SegmentKeepsGridAndUsesTheSelectedColumnsProjectionStyle(bool styled, bool round, bool placed)
    {
        var cutColumn = Column(21, "B-1");
        cutColumn.Geometry = new GeometryData
        {
            BoundingBox = [0, 0, 0.25, 0.5, 0.5, 0.75],
            Instances = placed ? [new GeoInstance { SymbolId = 22, Transform = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0] }] : null,
            Faces = [new GeoFace
            {
                AnalyticCylinderAxis = [0, 0, 1],
                AnalyticCylinderOrigin = [0.25, 0.25, 0.25],
                AnalyticCylinderRadius = round ? 0.25 : 0.04,
                OuterVertices = [[0.5, 0.25, 0.25], [0.25, 0.5, 0.25], [0.5, 0.25, 0.75]],
            }],
        };
        var data = new RevitFileInfo
        {
            Elements = [Level(10, "Lower", 0), Level(11, "Upper", 1), Column(20, "A-1"), cutColumn],
        };
        if (styled)
        {
            const int category = (int)BuiltInCategory.OST_StructuralColumns;
            data.GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
            {
                [20] = (category, -1, 1, 2, 255, 50),
                [21] = (category, -1, 2, 1, 0, -1),
            };
            data.PenWidthTable = (new Dictionary<int, double[]> { [100] = [0.24 / 864, 0.9 / 864, 1.44 / 864] }, [0.36 / 864]);
            data.LinePatterns = new Dictionary<int, (string, List<(double, int)>)>
            {
                [50] = ("Short dashes", [(0.6 / 864, 0), (0.4 / 864, 1)]),
            };
        }
        var doc = RvtDocument.FromInfo(data);
        var text = new GraphicalColumnSchedule.TextStyle(0.006, false);
        var schedule = new GraphicalColumnSchedule([10, 11], new HashSet<int> { 11 },
            [new(-1, -1, 0, 0, [20]), new(-1, -1, 0, 0, [21])], 1, 0.01, 0.1, 0.1, 0.05, 0.1, 0.05,
            0, 0, false, "", text, text, text);
        if (styled && round)
            schedule = schedule with
            {
                ElementProjections = new Dictionary<int, ProjectionLineStyle> { [21] = new(3, null, null) },
            };
        var page = new PdfDocument().AddPage(new(220, 270));
        var placement = new GraphicalColumnPlacement(30, [0, 0, 0], 2, 2, null, null);
        var bounds = SheetComposer.DrawGraphicalColumnSchedule(page, doc, schedule, placement, 10, 170);

        Assert.NotNull(bounds);
        Assert.Equal(75.512, bounds.Value.Y, 3);
        Assert.Equal(48.768, bounds.Value.Height, 3);
        Assert.Equal(styled ? 2 : 3, page.Content.Split(" re S\n", StringSplitOptions.None).Length - 1);
        if (styled)
        {
            Assert.Contains("0.36 w\n0 G\n", page.Content);
            Assert.Contains(round ? "1.44 w\n0 G\n1 0 0 RG\n" : "0.9 w\n0 G\n1 0 0 RG\n", page.Content);
            Assert.Contains("[0.46 0.4 0.6 0.4", page.Content);
            Assert.Contains("[] 0 d\n", page.Content);
        }
        else
            Assert.Contains(" 4.32 4.32 re S\n", page.Content);
        const string grayStroke = "0.498 0.498 0.498 RG\n";
        Assert.Equal(round && !placed ? 2 : 0, page.Content.Split(grayStroke, StringSplitOptions.None).Length - 1);
        if (round && !placed)
            Assert.Contains((styled ? "1.44" : "0.5102") + " w\n0 G\n" + grayStroke, page.Content);
        Assert.Contains("(A-1)", page.Content);
        Assert.Contains("(B-1)", page.Content);
        Assert.Contains("(Lower)", page.Content);
        Assert.DoesNotContain("(Upper)", page.Content);

        static Element Level(int id, string name, double elevation) => new()
        {
            Id = id, Name = name,
            Parameters = [new(new Parameter.DefinitionData((int)BuiltInParameter.LEVEL_ELEV, "Elevation"))
                { StorageType = StorageType.Double, Value = elevation }],
        };

        static Element Column(int id, string location) => new()
        {
            Id = id, BoundingBox = [0, 0, 0, 0.5, 0.5, 1],
            Parameters = [new(new Parameter.DefinitionData((int)BuiltInParameter.COLUMN_LOCATION_MARK, "Column Location Mark"))
                { StorageType = StorageType.String, Value = location }],
        };
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(1, 0, 0)]
    [InlineData(2, 1, 1)]
    [InlineData(3, 1, 0)]
    public void ScheduleFinerThanCoarseDrawsTheLinesTheFamilyFacesAlongItsView(int detailLevel, int always, int mediumOnly)
    {
        const int subcategory = 555, hiddenSubcategory = 556;
        static ViewFacingLine Line(double[] axis, int style, (int, int)? condition = null) =>
            new([0.25, 0, 0.25], [0.25, 0, 0.75], axis, style, condition);
        var column = new Element { Id = 20, BoundingBox = [0, 0, 0, 0.5, 0.5, 1] };
        column.Geometry = new GeometryData
        {
            // The second line is for Medium only, the third faces a plan, the subcategory of the last is hidden.
            ViewFacingLines = [Line([0, 1, 0], 900), Line([0, 1, 0], 901, (3, 2)), Line([0, 0, -1], 902),
                Line([0, 1, 0], 903)],
        };
        var data = new RevitFileInfo
        {
            Elements = [Level(10, "Lower", 0), Level(11, "Upper", 1), column],
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
            {
                [900] = (subcategory, -1, 1, 1, 0x0000ff, -1),
                [901] = (subcategory, -1, 1, 1, 0x00ff00, -1),
                [902] = (subcategory, -1, 1, 1, 0xff0000, -1),
                [903] = (hiddenSubcategory, -1, 1, 1, 0x00ffff, -1),
            },
        };
        var text = new GraphicalColumnSchedule.TextStyle(0.006, false);
        var schedule = new GraphicalColumnSchedule([10, 11], new HashSet<int>(), [new(-1, -1, 0, 0, [20])], 1, 0.01,
            0.1, 0.1, 0.05, 0.1, 0.05, 0, 0, false, "", text, text, text)
        {
            DetailLevel = detailLevel,
            HiddenCategories = new HashSet<int> { hiddenSubcategory },
        };
        var page = new PdfDocument().AddPage(new(220, 270));
        var placement = new GraphicalColumnPlacement(30, [0, 0, 0], 1, 1, null, null);
        Assert.NotNull(SheetComposer.DrawGraphicalColumnSchedule(page, RvtDocument.FromInfo(data), schedule, placement, 10, 170));

        int Strokes(string color) => page.Content.Split(color + " RG\n", StringSplitOptions.None).Length - 1;
        Assert.Equal(always, Strokes("1 0 0"));
        Assert.Equal(mediumOnly, Strokes("0 1 0"));
        Assert.Equal(0, Strokes("0 0 1"));
        Assert.Equal(0, Strokes("1 1 0"));

        static Element Level(int id, string name, double elevation) => new()
        {
            Id = id, Name = name,
            Parameters = [new(new Parameter.DefinitionData((int)BuiltInParameter.LEVEL_ELEV, "Elevation"))
                { StorageType = StorageType.Double, Value = elevation }],
        };
    }

    [Theory]
    [InlineData(1, 1, 1, false, 1, 0)] // coarse, steel, symbol from the project: one line in place of the outline
    [InlineData(1, 1, 1, true, 0, 0)] // its Stick Symbols subcategory is hidden
    [InlineData(2, 1, 1, false, 0, 1)] // medium
    [InlineData(1, 2, 0, false, 0, 1)] // concrete
    [InlineData(1, 1, 0, false, 0, 1)] // the family draws its own symbol
    public void CoarseScheduleDrawsASteelColumnWithAProjectSymbolAsOneLine(int detailLevel, int material,
        int representation, bool hidden, int sticks, int outlines)
    {
        const int stickCategory = (int)BuiltInCategory.OST_StructuralColumnStickSymbols;
        var column = new Element
        {
            Id = 20, BoundingBox = [0, 0, 0, 0.5, 0.5, 1], NativeRootClassName = "FamilyInstance",
            NativeListFields = new(new Dictionary<string, int> { [TfClassNames.Key("FamilyInstance", "m_masterSymbolId")] = 80 }),
        };
        var symbol = new Element
        {
            Id = 80,
            NativeListFields = new(new Dictionary<string, int> { [TfClassNames.Key("FamilySymbol", "m_familyId")] = 81 }),
        };
        var family = new Element
        {
            Id = 81,
            NativeListFields = new(new Dictionary<string, int>
            {
                [TfClassNames.Key("FamilyBase", "m_eStructMaterialType")] = material,
                [TfClassNames.Key("FamilyBase", "m_eSymbolicRepType")] = representation,
            }),
        };
        var data = new RevitFileInfo
        {
            Elements = [Level(10, "Lower", 0), Level(11, "Upper", 1), column, symbol, family],
            GraphicsStylePens = new Dictionary<int, (int, int, int, int, int, int)>
                { [90] = (stickCategory, -1, 1, 1, 0x0000ff, -1) },
        };
        var text = new GraphicalColumnSchedule.TextStyle(0.006, false);
        var schedule = new GraphicalColumnSchedule([10, 11], new HashSet<int>(), [new(-1, -1, 0, 0, [20])], 1, 0.01,
            0.1, 0.1, 0.05, 0.1, 0.05, 0, 0, false, "", text, text, text)
        {
            DetailLevel = detailLevel,
            HiddenCategories = hidden ? new HashSet<int> { stickCategory } : null,
        };
        var page = new PdfDocument().AddPage(new(220, 270));
        var placement = new GraphicalColumnPlacement(30, [0, 0, 0], 1, 1, null, null);
        Assert.NotNull(SheetComposer.DrawGraphicalColumnSchedule(page, RvtDocument.FromInfo(data), schedule, placement, 10, 170));

        Assert.Equal(sticks, page.Content.Split("1 0 0 RG\n", StringSplitOptions.None).Length - 1);
        // The other rectangle is the frame of the band.
        Assert.Equal(1 + outlines, page.Content.Split(" re S\n", StringSplitOptions.None).Length - 1);

        // The override of the subcategory in the view wins over the Object Styles.
        var overridden = new PdfDocument().AddPage(new(220, 270));
        SheetComposer.DrawGraphicalColumnSchedule(overridden, RvtDocument.FromInfo(data),
            schedule with { StickProjection = new(null, 0x00ff00, null) }, placement, 10, 170);
        Assert.Equal(sticks, overridden.Content.Split("0 1 0 RG\n", StringSplitOptions.None).Length - 1);

        static Element Level(int id, string name, double elevation) => new()
        {
            Id = id, Name = name,
            Parameters = [new(new Parameter.DefinitionData((int)BuiltInParameter.LEVEL_ELEV, "Elevation"))
                { StorageType = StorageType.Double, Value = elevation }],
        };
    }

    [Theory]
    [InlineData(true, true, "0.502 0.251 0.251 rg")]
    [InlineData(true, false, "0 1 0 rg")]
    [InlineData(false, true, null)]
    public void FlatColorScheduleFillsAColumnWithTheSolidSurfacePatternBeforeTheShadingColor(bool flatColors,
        bool solidPattern, string? expected)
    {
        var column = new Element
        {
            Id = 20, BoundingBox = [0, 0, 0, 0.5, 0.5, 1],
            Parameters = [new(new Parameter.DefinitionData((int)BuiltInParameter.STRUCTURAL_MATERIAL_PARAM, "Material"))
                { StorageType = StorageType.ElementId, Value = 60 }],
        };
        var material = new Element
        {
            Id = 60,
            Parameters = [new(new Parameter.DefinitionData((int)BuiltInParameter.MATERIAL_PARAM_COLOR, "Color"))
                { StorageType = StorageType.Integer, Value = 0x00ff00 }],
        };
        var data = new RevitFileInfo
        {
            Elements = [Level(10, "Lower", 0), Level(11, "Upper", 1), column, material],
            MaterialPatterns = new Dictionary<int, (int, int, int?)> { [60] = (-1, solidPattern ? 70 : -1, 0x404080) },
            FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)>
                { [70] = ("Solid fill", []) },
        };
        var text = new GraphicalColumnSchedule.TextStyle(0.006, false);
        var schedule = new GraphicalColumnSchedule([10, 11], new HashSet<int>(), [new(-1, -1, 0, 0, [20])], 1, 0.01,
            0.1, 0.1, 0.05, 0.1, 0.05, 0, 0, flatColors, "", text, text, text);
        var page = new PdfDocument().AddPage(new(220, 270));
        var placement = new GraphicalColumnPlacement(30, [0, 0, 0], 1, 1, null, null);
        Assert.NotNull(SheetComposer.DrawGraphicalColumnSchedule(page, RvtDocument.FromInfo(data), schedule, placement, 10, 170));

        if (expected != null) Assert.Contains(expected + "\n", page.Content);
        else Assert.DoesNotContain(" rg\n", page.Content);

        static Element Level(int id, string name, double elevation) => new()
        {
            Id = id, Name = name,
            Parameters = [new(new Parameter.DefinitionData((int)BuiltInParameter.LEVEL_ELEV, "Elevation"))
                { StorageType = StorageType.Double, Value = elevation }],
        };
    }

    /// <summary>A material that takes its colour from its render appearance has the shading colour where the file, read by its own schema,
    /// stores the same colour for the appearance.</summary>
    [Theory]
    [InlineData(false, true, null, true)]
    [InlineData(true, true, 0x00ff00, true)]
    [InlineData(true, true, 0x00fe00, false)]
    [InlineData(true, true, null, false)]
    [InlineData(true, false, 0x00ff00, false)]
    public void ShadingColorOfAMaterialWithARenderAppearance(bool renderAppearance, bool ownSchema, int? assetColor, bool painted)
    {
        var material = new Element
        {
            Id = 60, SerializedMaterialUsesRenderAppearance = renderAppearance, SerializedMaterialAssetColor = assetColor, ReadByOwnSchema = ownSchema,
            Parameters = [new(new Parameter.DefinitionData((int)BuiltInParameter.MATERIAL_PARAM_COLOR, "Color"))
                { StorageType = StorageType.Integer, Value = 0x00ff00 }],
        };

        Assert.Equal(painted, FillHatch.ShadingColor(RvtDocument.FromInfo(new RevitFileInfo { Elements = [material] }), 60) != null);
    }

    [Theory]
    [InlineData(2.4, 1170, 12.0)] // Courier New: the regular face's caps give 11.91 pt, printed at 12
    [InlineData(2.4, 1213, 11.5)] // the caps of the bold italic face give 11.49 pt
    [InlineData(2.4, 1467, 9.5)] // Arial
    [InlineData(3.0, 1467, 12.0)]
    public void NamedFontSizeFollowsTheRegularFaceInHalfPoints(double capMillimetres, int regularCap, double points)
    {
        Assert.Equal(points * 25.4 / 72, SheetComposer.NamedFontSize(capMillimetres, 2048, regularCap), 9);
    }

    [Theory]
    [InlineData(-634, 0, 3.518)] // Arial Black name standing above a level rule
    [InlineData(2254, 0, 6.2035)] // Arial Black elevation hanging under it
    [InlineData(1854, 67, 5.608)] // Arial "Column Locations" under the footer rule
    public void LabelsSitOneInsetFromTheirRuleByTheMetricsOfTheirFont(int ascentOrDescent, int lineGap, double reference)
    {
        // Distances from the rule to the baseline measured in the reference print of 9.5 pt labels, whose box is
        // inset 2.5 mm from the rule.
        double size = 9.5 * 25.4 / 72;
        Assert.InRange(2.5 + SheetComposer.LabelExtent(size, 2048, ascentOrDescent, lineGap),
            reference - 0.03, reference + 0.03);
    }

    [SkippableTheory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public void TagIsCentredByItsSystemLayoutWidthWhenItsFontIsRegularArial(bool vertical, bool regularArial)
    {
        const double millimetresPerPoint = 25.4 / 72, feet = 304.8, points = 12;
        const string text = "TAG9";
        const int attribute = 77;
        if (PdfFonts.TryFind(out _) is not { } font
            || !font.HasArialMetrics
            || !ArialLayout.TryMeasure(font, text, points * millimetresPerPoint, out double layoutWidth, out _, true))
            throw new SkipException("A font with the metrics of Arial is required.");

        var label = new TfBlockDeserializer.TitleBlockLabel(0, 0, 0, 0, 1, 1, 0, 0.01, 0.1, attribute, 0x80, 0, "", "");
        var data = new RevitFileInfo
        {
            Elements = [Level(10, "Lower", 0), Level(11, "Upper", 1), Column(20, 31), new() { Id = 31, Name = text }],
            GraphicalColumnTags = new Dictionary<int, List<GraphicalColumnTag>>
                { [30] = [new(20, 40, 10, 5, vertical)] },
            GraphicalColumnTagStyles = new Dictionary<int, (TfBlockDeserializer.TitleBlockLabel, double)>
                { [40] = (label, points) },
            RegularArialSymbolLabelStyles = regularArial ? new HashSet<int> { attribute } : new HashSet<int>(),
        };
        var plain = new GraphicalColumnSchedule.TextStyle(0.006, false);
        var schedule = new GraphicalColumnSchedule([10, 11], new HashSet<int>(),
            [new(-1, -1, 0, 0, [20])], 1, 0.01, 0.1, 0.1, 0.05, 0.1, 0.05, 0, 0, false, "", plain, plain, plain);
        var page = new PdfDocument { Font = font }.AddPage(new(220, 270));
        var placement = new GraphicalColumnPlacement(30, [0, 0, 0], 1, 1, null, null);
        Assert.NotNull(SheetComposer.DrawGraphicalColumnSchedule(page, RvtDocument.FromInfo(data), schedule, placement, 10, 170));

        // The tag head is 10 ft by 5 ft from the schedule origin at 1:100. Revit centres the text of regular Arial by
        // its width in the system layout, shifted a half pixel toward the start of the text; any other text is
        // centred by its glyph advances.
        double size = points * millimetresPerPoint;
        double along = regularArial
            ? -(layoutWidth / 2 + ArialLayout.HalfPixelMillimetres)
            : -page.MeasureText(text, size) / 2;
        double baseline = PlanPrinter.AnnotationLabelLayout(font, label, points, 0, 0).Baseline;
        string glyphs = string.Concat(text.Select(c => font.GlyphOf(c).ToString("X4", System.Globalization.CultureInfo.InvariantCulture)));
        var match = System.Text.RegularExpressions.Regex.Match(page.Content, vertical
            ? @"BT /F2 [\d.]+ Tf \S+ \S+ \S+ \S+ (\S+) (\S+) Tm <" + glyphs + "> Tj"
            : @"BT /F2 [\d.]+ Tf (\S+) (\S+) Td <" + glyphs + "> Tj");
        Assert.True(match.Success, page.Content);
        double drawnX = double.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) * millimetresPerPoint;
        double drawnY = double.Parse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture) * millimetresPerPoint;
        double headX = 10 + 10 * 0.01 * feet, headY = 170 + 5 * 0.01 * feet;
        Assert.Equal(vertical ? headX - baseline : headX + along, drawnX, 2);
        Assert.Equal(vertical ? headY + along : headY + baseline, drawnY, 2);

        static Element Level(int id, string name, double elevation) => new()
        {
            Id = id, Name = name,
            Parameters = [new(new Parameter.DefinitionData((int)BuiltInParameter.LEVEL_ELEV, "Elevation"))
                { StorageType = StorageType.Double, Value = elevation }],
        };

        static Element Column(int id, int typeId) => new() { Id = id, TypeId = typeId, BoundingBox = [0, 0, 0, 0.5, 0.5, 1] };
    }

    [SkippableFact]
    public void TitleHangsFromTheTopRuleByTheAscentOfItsFontInTheSystemLayout()
    {
        const double millimetresPerPoint = 25.4 / 72, feet = 304.8, points = 12;
        var font = PdfFonts.TryFindNamed("Courier New", true, true) ?? throw new SkipException("Courier New Bold Italic is required.");
        if (!ArialLayout.TryMeasureAscent("Courier New", true, true, points * millimetresPerPoint, out double ascent))
            throw new SkipException("The system layout of Courier New is required.");

        static Element Level(int id, string name, double elevation) => new()
        {
            Id = id, Name = name,
            Parameters = [new(new Parameter.DefinitionData((int)BuiltInParameter.LEVEL_ELEV, "Elevation"))
                { StorageType = StorageType.Double, Value = elevation }],
        };
        var doc = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [Level(10, "Lower", 0), Level(11, "Upper", 1),
                new() { Id = 50, Name = "Courier New", NativeRootClassName = "FontElem" }],
        });
        // The caps of 2.4 mm print Courier New at 12 pt. The title band is 1.5 ft high at 1:100.
        var plain = new GraphicalColumnSchedule.TextStyle(0.006, false);
        var title = new GraphicalColumnSchedule.TextStyle(2.4 / feet, true, 50, true);
        var schedule = new GraphicalColumnSchedule([10, 11], new HashSet<int>(),
            [new(-1, -1, 0, 0, [20])], 1, 0.01, 0.1, 0.1, 0.05, 0.1, 0.05, 1.5, 1.5, false, "AB", plain, plain, title);
        var page = new PdfDocument { Font = font }.AddPage(new(220, 270));
        var placement = new GraphicalColumnPlacement(30, [0, 0, 0], 1, 1, null, null);
        Assert.NotNull(SheetComposer.DrawGraphicalColumnSchedule(page, doc, schedule, placement, 10, 170));

        double bandTop = 170 + (1 * 0.01 + 0.05) * feet + 1.5 * 0.01 * feet;
        var match = System.Text.RegularExpressions.Regex.Match(page.Content,
            @"BT /F\d+ [\d.]+ Tf \S+ \S+ \S+ \S+ (\S+) (\S+) Tm <[0-9A-F]+> Tj ET");
        Assert.True(match.Success, page.Content);
        double drawn = double.Parse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture) * millimetresPerPoint;
        Assert.Equal(bandTop - ascent, drawn, 2);
    }

    [Fact]
    public void TitleIsCentredAboveTheGridWithTheReferenceShift()
    {
        static Element Level(int id, string name, double elevation) => new()
        {
            Id = id, Name = name,
            Parameters = [new(new Parameter.DefinitionData((int)BuiltInParameter.LEVEL_ELEV, "Elevation"))
                { StorageType = StorageType.Double, Value = elevation }],
        };
        var doc = RvtDocument.FromInfo(new RevitFileInfo { Elements = [Level(10, "Lower", 0), Level(11, "Upper", 1)] });
        var text = new GraphicalColumnSchedule.TextStyle(0.006, false);
        // One row of two columns, 0.1 ft cells and 0.1 ft level columns, with a 0.1 ft title band.
        var schedule = new GraphicalColumnSchedule([10, 11], new HashSet<int>(),
            [new(-1, -1, 0, 0, [20]), new(-1, -1, 0, 0, [21])], 2, 0.01, 0.1, 0.1, 0.05, 0.1, 0.05,
            0.1, 0.1, false, "AB", text, text, text);
        var page = new PdfDocument().AddPage(new(220, 270));
        var placement = new GraphicalColumnPlacement(30, [0, 0, 0], 1, 1, null, null);
        Assert.NotNull(SheetComposer.DrawGraphicalColumnSchedule(page, doc, schedule, placement, 10, 170));

        // No font is set, so the text takes the standard font with half an em per character at 0.006 ft / 0.7.
        const double feet = 304.8, em = 0.006 * feet / 0.7;
        double right = 10 + 2 * 0.1 * feet + 2 * 0.1 * feet;
        double expected = ((10 + right) / 2 + 1.905 - em / 2) * 72 / 25.4;
        var match = System.Text.RegularExpressions.Regex.Match(page.Content,
            @"BT /F1 [\d.]+ Tf ([\d.]+) [\d.]+ Td \(AB\) Tj ET");
        Assert.True(match.Success, page.Content);
        Assert.Equal(expected, double.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), 2);
    }
}
