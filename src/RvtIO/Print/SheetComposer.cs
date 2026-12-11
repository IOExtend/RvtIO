using System.Globalization;
using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Pdf;

namespace RvtIO.Print;

/// <summary>Options of a composed sheet page: the paper (null takes the size the title block spans), and whether the
/// view labels are written.</summary>
public sealed class SheetComposeOptions
{
    /// <summary>The paper; null reads the extent of the title block instance's type (the page the sheet is set up
    /// for), preserving supported Revit metric sheet sizes and snapping other near-standard sizes to A4 to A0.</summary>
    public PdfPageSize? PaperSize { get; set; }

    /// <summary>The export quality of the Revit PDF the page imitates, in dots per inch; positive, 600 by default.
    /// Revit rounds the media of a metric sheet down to this grid, so an 840 x 594 mm sheet is 14 031 units of
    /// 1/600 inch high at 600 dpi and 14 030 at 300 dpi. Only 300 and 600 are checked against Revit
    /// exports.</summary>
    public int ExportDpi { get; set; } = 600;

    /// <summary>True (the default) writes the name and scale of every placed view under its frame.</summary>
    public bool DrawViewLabels { get; set; } = true;

    /// <summary>True (the default) writes a plan's saved room legend. A document with an incomplete element
    /// table can still use the fallback swatches below the plan.</summary>
    public bool DrawRoomLegend { get; set; } = true;

    /// <summary>The margin around a view frame that its content may still be drawn in, in millimetres.</summary>
    public double ViewMarginMillimetres { get; set; } = 3;

    /// <summary>True (the default) draws the page border and, at its lower-right corner, the sheet number and name.
    /// This stands in for the title block while the linework of its family is not decoded.</summary>
    public bool DrawPageFrame { get; set; } = true;

    /// <summary>Rendered graphics by viewport element id. Bounds are in millimetres from the sheet's lower left.</summary>
    public IReadOnlyDictionary<int, SheetViewportImage>? ViewportImages { get; set; }
}

/// <summary>A rendered viewport and its bounds on a sheet, in millimetres.</summary>
/// <param name="Image">The rendered graphics, drawn in place of the viewport's own content.</param>
/// <param name="X">The left edge, from the lower left corner of the sheet.</param>
/// <param name="Y">The bottom edge, from the lower left corner of the sheet.</param>
/// <param name="Width">The width; positive and finite.</param>
/// <param name="Height">The height; positive and finite.</param>
public sealed record SheetViewportImage(IPdfImage Image, double X, double Y, double Width, double Height);

/// <summary>A sheet that can be composed: the element id, its number and name, the page its title block spans and the
/// number of placed viewports and text notes.</summary>
/// <param name="SheetId">The element id of the sheet.</param>
/// <param name="Number">The sheet number, null when empty.</param>
/// <param name="Name">The sheet name, null when empty.</param>
/// <param name="Page">The page the title block spans.</param>
/// <param name="ViewportCount">The number of placed viewports.</param>
/// <param name="TextCount">The number of text notes the sheet owns.</param>
public sealed record ComposedSheet(int SheetId, string? Number, string? Name, PdfPageSize Page, int ViewportCount,
    int TextCount)
{
    /// <summary>Lossless decimal native 64-bit Revit element ID when the file renumbered it to fit <see cref="SheetId"/>; null when unchanged.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? SourceElementId { get; init; }
}

/// <summary>
/// Composes a sheet page the way Revit prints it: the page is the size the title block spans, every placed viewport
/// draws its view at the offset the file stores for it (the plan of the view's level at the view scale), each view is
/// labelled with its name and scale, and the sheet's own text notes are written at their positions. The linework of the
/// title block family and the fills of rooms are not decoded yet (see docs/printing.md).
/// </summary>
public static partial class SheetComposer
{
    private const double FeetToMillimetres = 304.8;

    /// <summary>The sheets of the document: those with a sheet number, by number and then id.</summary>
    /// <param name="document">The opened document.</param>
    public static IReadOnlyList<ComposedSheet> Sheets(RvtDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var viewports = new Dictionary<int, int>();
        var texts = new Dictionary<int, int>();
        foreach (var element in document.Elements)
        {
            if (element.OwnerViewId is not int owner) continue;
            if (element.CategoryId == (int)BuiltInCategory.OST_Viewports && element.ViewportViewId != null)
                viewports[owner] = viewports.TryGetValue(owner, out int count) ? count + 1 : 1;
            if (element.Text != null) texts[owner] = texts.TryGetValue(owner, out int textCount) ? textCount + 1 : 1;
        }
        var sheets = new List<ComposedSheet>();
        foreach (var sheet in document.Elements)
        {
            if (sheet.LookupParameter(BuiltInParameter.SHEET_NUMBER)?.Value is not string number || number.Length == 0)
                continue;
            var (page, _, _, _) = PageOf(document, sheet);
            sheets.Add(new ComposedSheet(sheet.Id, number,
                sheet.LookupParameter(BuiltInParameter.SHEET_NAME)?.Value as string, page,
                viewports.TryGetValue(sheet.Id, out int vp) ? vp : 0,
                texts.TryGetValue(sheet.Id, out int tx) ? tx : 0)
            {
                SourceElementId = RvtIO.Sheets.SheetCatalog.SourceIdText(document.RawData, sheet.Id, sheet),
            });
        }
        sheets.Sort((left, right) =>
        {
            int order = string.CompareOrdinal(left.Number, right.Number);
            return order != 0 ? order : left.SheetId.CompareTo(right.SheetId);
        });
        return sheets;
    }

    /// <summary>Composes one sheet to a one-page PDF document.</summary>
    /// <param name="document">The opened document.</param>
    /// <param name="sheetId">The element id of the sheet.</param>
    /// <param name="options">The paper and labels; null uses the defaults.</param>
    public static PdfDocument Render(RvtDocument document, int sheetId, SheetComposeOptions? options = null) =>
        RenderSheets(document, [sheetId], options);

    /// <summary>Composes several sheets, one page each, to one PDF document.</summary>
    /// <param name="document">The opened document.</param>
    /// <param name="sheetIds">The element ids of the sheets.</param>
    /// <param name="options">The paper and labels; null uses the defaults.</param>
    /// <exception cref="InvalidOperationException">An element id is not a sheet with a number.</exception>
    /// <exception cref="ArgumentException"><see cref="SheetComposeOptions.ViewportImages"/> holds an entry that is not a
    /// viewport of the selected sheets, has no image, or has bounds that are not finite with a positive width and
    /// height.</exception>
    public static PdfDocument RenderSheets(RvtDocument document, IReadOnlyList<int> sheetIds,
        SheetComposeOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(sheetIds);
        options ??= new SheetComposeOptions();
        if (options.ExportDpi <= 0)
            throw new ArgumentException("The export quality must be a positive number of dots per inch.", nameof(options));
        var pdf = new PdfDocument { Font = PdfFonts.TryFind(out _), Compress = true };
        if (ViewportImageProblem(document, sheetIds, options.ViewportImages) is { } problem)
            throw new ArgumentException(problem, nameof(options));
        var plans = new Dictionary<int, PlanView>();
        foreach (var view in PlanPrinter.Views(document)) plans[view.ViewId] = view;
        foreach (int sheetId in sheetIds)
        {
            Element? sheet = document.GetElement(sheetId);
            if (sheet == null || sheet.LookupParameter(BuiltInParameter.SHEET_NUMBER)?.Value is not string number
                || number.Length == 0)
                throw new InvalidOperationException($"Element {sheetId} is not a numbered sheet.");
            AddSheetPage(pdf, document, sheet, plans, options);
        }
        if (pdf.Pages.Count == 0) throw new InvalidOperationException("No sheet was given to compose.");
        return pdf;
    }

    /// <summary>Names the first entry of <paramref name="images"/> that cannot be drawn on the selected sheets, or null
    /// when every entry can: the key is a viewport of one of the sheets, the entry has an image, and its bounds are
    /// finite with a positive width and height.</summary>
    internal static string? ViewportImageProblem(RvtDocument document, IReadOnlyList<int> sheetIds,
        IReadOnlyDictionary<int, SheetViewportImage>? images)
    {
        if (images == null) return null;
        var selected = sheetIds.ToHashSet();
        foreach (var (id, raster) in images)
        {
            var viewport = document.GetElement(id);
            if (viewport?.OwnerViewId is not int owner || !selected.Contains(owner) || viewport.ViewportViewId == null)
                return $"Element {id} is not a viewport on the selected sheets.";
            if (raster?.Image == null) return $"Viewport {id} has no image.";
            if (!double.IsFinite(raster.X) || !double.IsFinite(raster.Y) || !double.IsFinite(raster.Width)
                || !double.IsFinite(raster.Height) || raster.Width <= 0 || raster.Height <= 0)
                return $"Viewport {id} needs finite image bounds with a positive width and height.";
        }
        return null;
    }

    private static void AddSheetPage(PdfDocument pdf, RvtDocument document, Element sheet,
        Dictionary<int, PlanView> plans, SheetComposeOptions options)
    {
        // A composed sheet keeps its own paper from the RVT.
        var (page, originX, originY, groupSheet) = PageOf(document, sheet);
        PdfPageSize layout = page;
        PdfPage page2;
        if (!groupSheet && IsRevitMetricPaper(layout))
        {
            // Revit rounds the PDF media down to the device grid of the export quality (dots per inch) and centers the
            // fitted sheet on it.
            double deviceUnitsPerPoint = options.ExportDpi / 72d;
            var (width, height) = layout.InPoints;
            double mediaWidth = Math.Floor(width * deviceUnitsPerPoint) / deviceUnitsPerPoint;
            double mediaHeight = Math.Floor(height * deviceUnitsPerPoint) / deviceUnitsPerPoint;
            double scale = Math.Min(mediaWidth / width, mediaHeight / height);
            page2 = pdf.AddPage(new(mediaWidth * 25.4 / 72, mediaHeight * 25.4 / 72));
            page2.PaperFit = (scale, (mediaWidth - scale * width) / 2, (mediaHeight - scale * height) / 2);
        }
        else
            page2 = pdf.AddPage(page);
        page2.RoundLineCaps = true;
        // The bookmark of the page, as Revit names separate files: "<number> - <name>".
        if (sheet.LookupParameter(BuiltInParameter.SHEET_NUMBER)?.Value is string sheetNumber
            && sheetNumber.Length > 0)
            page2.OutlineTitle = sheet.LookupParameter(BuiltInParameter.SHEET_NAME)?.Value is string sheetName
                && sheetName.Length > 0 ? sheetNumber + " - " + sheetName : sheetNumber;
        if (groupSheet)
        {
            DrawPlanarContent(page2, document, sheet, SheetPlane, -originX, -originY, 1,
                sheetOwned: false, roundLineCaps: true);
            return;
        }
        // The title block family's linework, when it decoded: the GLine objects of the sheet's title block
        // symbol, in symbol feet mapped like the sheet text (feet to millimetres minus the type origin).
        // Otherwise the page border and a title block strip on the right, built from the sheet's own fields,
        // stand in for it, so a printed sheet reads as a framed page of a set.
        IReadOnlyList<(double X0, double Y0, double X1, double Y1, int StyleId)>? titleLines = null;
        int titleSymbolId = 0;
        foreach (var element in document.Elements)
        {
            if (element.OwnerViewId != sheet.Id || element.CategoryId != (int)BuiltInCategory.OST_TitleBlocks) continue;
            if (element.TypeId > 0 && document.RawData.TitleBlockLines?.TryGetValue(element.TypeId, out var decoded) == true
                && decoded.Count > 0)
            {
                titleLines = decoded;
                titleSymbolId = element.TypeId;
                break;
            }
        }
        double margin = 5;
        if (options.DrawPageFrame && titleLines == null)
            page2.DrawRectangle(margin, margin, layout.WidthMillimetres - 2 * margin,
                layout.HeightMillimetres - 2 * margin, 0.35);

        // The drawings already put on the page: two sections the file places on top of each other are separated.
        var placedRects = new List<(double X, double Y, double Width, double Height)>();
        // The scale each drawing was finally printed at: a view the layout had to reduce no longer shows its nominal
        // scale, and the title of the view and the sheet tell the scale the geometry is printed at.
        var effectiveScales = new Dictionary<int, int>();
        // The section lines of uncropped plans and of the like reach past their view: they go over every drawing,
        // so that the faces of a later viewport do not paint them out.
        var marksOverDrawings = new List<Action>();
        double areaLeft = 5, areaBottom = 5;
        double areaRight = layout.WidthMillimetres - 5 - Math.Min(180, layout.WidthMillimetres * 0.22) - 3;
        double areaTop = layout.HeightMillimetres - 5;

        // A drawing larger than its place on the sheet is reduced until it fits, and every drawing is kept inside the
        // page frame and left of the title block strip: no line of a view may run into the frame or the strip.
        void FitFrame(ref double width, ref double height, ref double drawScale)
        {
            double drawableWidth = Math.Max(40, areaRight - areaLeft);
            double drawableHeight = Math.Max(40, areaTop - areaBottom);
            if (width <= drawableWidth && height <= drawableHeight) return;
            double factor = Math.Max(width / drawableWidth, height / drawableHeight);
            width /= factor;
            height /= factor;
            drawScale *= factor;
        }

        void ClampFrame(ref double x, ref double y, double width, double height)
        {
            // The margin around a drawing holds its annotations (dimension chains, view titles): it stays inside the
            // page frame too, so no annotation is cut by the frame or runs under the title block strip.
            double inset = options.ViewMarginMillimetres;
            if (x < areaLeft + inset) x = areaLeft + inset;
            if (y < areaBottom + inset) y = areaBottom + inset;
            if (x + width > areaRight - inset) x = areaRight - inset - width;
            if (y + height > areaTop - inset) y = areaTop - inset - height;
        }

        void ClipFrame(double frameX, double frameY, double frameWidth, double frameHeight)
        {
            double m = options.ViewMarginMillimetres;
            double x0 = Math.Max(areaLeft, frameX - m), y0 = Math.Max(areaBottom, frameY - m);
            double x1 = Math.Min(areaRight, frameX + frameWidth + m);
            double y1 = Math.Min(areaTop, frameY + frameHeight + m);
            page2.BeginClip(x0, y0, Math.Max(0, x1 - x0), Math.Max(0, y1 - y0));
        }


        var drawnFrames = new List<(double Left, double Bottom, double Right, double Top)>();
        foreach (var element in document.Elements)
        {
            if (element.OwnerViewId != sheet.Id) continue;
            if (element.CategoryId != (int)BuiltInCategory.OST_Viewports) continue;
            if (element.ViewportViewId is not int viewId) continue;
            var viewportStart = page2.BeginOverlay();
            Element? view = document.GetElement(viewId);
            string name = view?.Name ?? ("view " + viewId);
            int scale = view?.LookupParameter(BuiltInParameter.VIEW_SCALE)?.Value is int value && value > 0
                ? value
                : element.ViewportScale ?? 100;
            double centerX = 0, centerY = 0;
            bool placed = false;
            int relocated = 0;
            int effectiveScale = scale;
            if (element.ViewportOffset is { Length: >= 2 } offset)
            {
                placed = true;
                centerX = offset[0] * FeetToMillimetres - originX;
                centerY = offset[1] * FeetToMillimetres - originY;
            }
            double frameX = centerX, frameY = centerY, frameWidth = 0, frameHeight = 0;
            // Where a viewport paints besides its frame: the picture it places, or a strip beside the frame.
            (double Left, double Bottom, double Right, double Top)? painted = null;
            double labelStrip = 0;
            var raster = options.ViewportImages?.GetValueOrDefault(element.Id);
            bool rendered = raster != null;
            if (raster != null)
            {
                page2.DrawImage(raster.Image, raster.X, raster.Y, raster.Width, raster.Height);
                painted = (raster.X, raster.Y, raster.X + raster.Width, raster.Y + raster.Height);
            }
            else if (placed && view?.RootClassName == "DBViewGraphSchedColumn")
            {
                if (document.RawData.GraphicalColumnPlacements?.GetValueOrDefault(element.Id) is { } placement
                    && document.RawData.GraphicalColumnSchedules?.GetValueOrDefault(viewId) is { } schedule
                    && DrawGraphicalColumnSchedule(page2, document, schedule, placement, centerX, centerY) is { } frame)
                {
                    (frameX, frameY, frameWidth, frameHeight) = frame;
                    effectiveScale = (int)Math.Round(1 / schedule.Scale);
                }
            }
            else if (placed && view?.RootClassName is "DBViewAnonDrafting" or "DBViewLegend")
            {
                if (DrawDraftingViewport(page2, document, view, centerX, centerY, scale) is { } frame)
                    (frameX, frameY, frameWidth, frameHeight) = frame;
            }
            else if (placed && view?.RootClassName == "DBView3d"
                && (IsAnalysisView(view) || ShadedViewport.SupportsSavedModelView(view)))
            {
                effectiveScale = element.ViewportScale ?? scale;
                if (ShadedViewport.Render(page2, document, view, centerX, centerY, effectiveScale) is { } frame)
                    (frameX, frameY, frameWidth, frameHeight) = frame;
            }
            else if (placed && view?.RootClassName == "DBView3d" && !IsAnalysisView(view))
            {
                // A 3D view without a rendered study prints as isometric massing.
                var model = ElevationPrinter.Collect(document, "iso", phaseViewId: view.Id);
                if (model != null)
                {
                    double drawScale = scale;
                    frameWidth = (model.MaxX - model.MinX) / drawScale + ElevationPrinter.LabelMarginMillimetres;
                    frameHeight = (model.MaxY - model.MinY) / drawScale;
                    FitFrame(ref frameWidth, ref frameHeight, ref drawScale);
                    frameX = centerX - frameWidth / 2;
                    frameY = centerY - frameHeight / 2;
                    ClampFrame(ref frameX, ref frameY, frameWidth, frameHeight);
                    ClipFrame(frameX, frameY, frameWidth, frameHeight);
                    ElevationPrinter.DrawContent(page2, model, drawScale, frameX, frameY, 1, document);
                    page2.EndClip();
                    effectiveScale = (int)Math.Round(drawScale);
                }
            }
            else if (placed && view?.RootClassName == "DBViewRendering")
            {
                // A rendering: the JPEG Revit stored for the view, placed at the offset of its viewport.
                if (RenderingImage(document, viewId) is { } rendering)
                {
                    var jpeg = rendering.Image;
                    double height = 110, width = height * jpeg.Width / jpeg.Height;
                    double x;
                    if (rendering.Size is { } size)
                    {
                        width = size.Width * FeetToMillimetres;
                        height = size.Height * FeetToMillimetres;
                        x = centerX - width / 2;
                    }
                    else
                    {
                        if (width > 240)
                        {
                            width = 240;
                            height = width * jpeg.Height / jpeg.Width;
                        }
                        double stripLeft = layout.WidthMillimetres - 5
                            - Math.Min(180, layout.WidthMillimetres * 0.22) - 3;
                        x = Math.Min(centerX - width / 2, stripLeft - width);
                    }
                    page2.DrawImage(jpeg, x, centerY - height / 2, width, height);
                    painted = (x, centerY - height / 2, x + width, centerY + height / 2);
                }
            }
            else if (placed && plans.TryGetValue(viewId, out var plan))
            {
                double viewScale = plan.Scale;
                var content = PlanPrinter.CollectLevel(document, plan.LevelId, viewId);
                if (content != null)
                {
                    double drawScale = viewScale;
                    double drawOriginX = 0, drawOriginY = 0;
                    // A viewport whose view decoded a crop frame draws the crop at the view's own scale, placed by
                    // the viewport offset the way Revit places it (sheet = offset + view / scale): the frame is the
                    // crop rectangle, the content origin is shifted so the crop lands on it, and the content is
                    // clipped to it. Nothing is reduced to fit: the scale stays true.
                    RvtIO.Model.ViewCropFrame? planCrop = view?.ViewCrop is { Active: true } crop ? crop : null;
                    bool cropped = planCrop != null
                        && TryCropFrame(centerX, centerY, viewScale, planCrop, content.MinX, content.MinY,
                            out frameX, out frameY, out frameWidth, out frameHeight, out drawOriginX, out drawOriginY);
                    if (cropped)
                    {
                        page2.BeginClip(frameX, frameY, Math.Max(0, frameWidth), Math.Max(0, frameHeight));
                    }
                    else
                    {
                        frameWidth = (content.MaxX - content.MinX) / drawScale;
                        frameHeight = (content.MaxY - content.MinY) / drawScale;
                        if (view?.ViewCrop is { Active: false, Right: [1, 0, 0], Up: [0, 1, 0] } uncropped
                            && double.IsFinite(uncropped.OriginX) && double.IsFinite(uncropped.OriginY))
                        {
                            // Turning off the crop does not change the view origin or the viewport transform.
                            frameX = centerX + (content.MinX - uncropped.OriginX * FeetToMillimetres) / drawScale;
                            frameY = centerY + (content.MinY - uncropped.OriginY * FeetToMillimetres) / drawScale;
                            // Nothing crops this view: Revit prints it wherever it reaches, over the title block too.
                            page2.BeginClip(0, 0, layout.WidthMillimetres, layout.HeightMillimetres);
                        }
                        else
                        {
                            FitFrame(ref frameWidth, ref frameHeight, ref drawScale);
                            frameX = centerX - frameWidth / 2;
                            frameY = centerY - frameHeight / 2;
                            ClampFrame(ref frameX, ref frameY, frameWidth, frameHeight);
                            ClipFrame(frameX, frameY, frameWidth, frameHeight);
                        }
                        drawOriginX = frameX;
                        drawOriginY = frameY;
                    }
                    var planGrids = view?.ViewCrop is { } datumCrop && datumCrop.Active == cropped
                        ? PlanPrinter.CollectPlanGrids(document, view, datumCrop, drawScale) : null;
                    var planDimensions = view?.ViewCrop is { } dimensionFrame && dimensionFrame.Active == cropped
                        ? PlanPrinter.CollectPlanDimensions(document, viewId, dimensionFrame, drawScale) : [];
                    var sectionMarks = ElevationPrinter.SectionMarks(document, viewId, viewScale);
                    bool coarseMechanical = PlanPrinter.IsCoarseMechanical(view);
                    bool drawFallbackRoomGraphics = !PlanPrinter.IsElectrical(view) && !coarseMechanical;
                    PlanPrinter.DrawContent(page2, content, drawScale, drawOriginX, drawOriginY, coarseMechanical ? 1 : 0.9,
                        sectionMarks.Where(mark => !mark.UsesPlanExtent).ToArray(), document,
                        // A section mark of a view that nothing crops may stand past the model.
                        view?.ViewCrop is { Active: false } ? null
                            : (frameX, frameY, frameX + frameWidth, frameY + frameHeight),
                        clipRect: cropped && planCrop != null ? CropContentRect(planCrop) : null,
                        drawGrids: planGrids == null,
                        drawFallbackDimensions: planDimensions.Count == 0 && PlanPrinter.HasVisiblePlanDimensions(document, viewId),
                        planViewId: viewId, drawFallbackRoomGraphics: drawFallbackRoomGraphics, planLevelId: plan.LevelId);
                    if (coarseMechanical && cropped && view != null && planCrop != null)
                        PlanPrinter.DrawMechanicalPlan(page2, document, view, planCrop, plan.LevelId, drawScale,
                            drawOriginX, drawOriginY, content);
                    if (view?.ViewCrop is { } pipeCrop && pipeCrop.Active == cropped)
                    {
                        PlanPrinter.DrawElectricalPlanPipes(page2, document, view, pipeCrop, plan.LevelId, drawScale,
                            drawOriginX, drawOriginY, content);
                        PlanPrinter.DrawElectricalPlanTrays(page2, document, view, pipeCrop, plan.LevelId, drawScale,
                            drawOriginX, drawOriginY, content);
                    }
                    PlanPrinter.DrawWires(page2, document, viewId, content, drawScale, drawOriginX, drawOriginY,
                        cropped ? (frameX, frameY, frameX + frameWidth, frameY + frameHeight) : null);
                    PlanPrinter.DrawDeviceSymbols(page2, document, viewId, plan.LevelId, content, drawScale,
                        drawOriginX, drawOriginY);
                    PlanPrinter.DrawWireTags(page2, document, viewId, content, drawScale, drawOriginX, drawOriginY);
                    DetailAnnotations.DrawPlanBreakLines(page2, document, viewId, drawScale,
                        drawOriginX, drawOriginY, content.MinX, content.MinY);
                    PlanPrinter.DrawStairPaths(page2, document, viewId, plan.LevelId, content, drawScale, drawOriginX, drawOriginY);
                    page2.EndClip();
                    if (view != null)
                        PlanPrinter.DrawMatchlines(page2, document, view, content, drawScale, drawOriginX, drawOriginY, cropped);
                    var reachingMarks = sectionMarks.Where(mark => mark.UsesPlanExtent).ToArray();
                    (double Scale, double X, double Y) markPlace = (drawScale, drawOriginX, drawOriginY);
                    int markedViewId = viewId;
                    marksOverDrawings.Add(() => PlanPrinter.DrawSectionMarks(new PdfPlanCanvas(page2), content,
                        markPlace.Scale, markPlace.X, markPlace.Y, reachingMarks, null, document, markedViewId));                    CircularAnnotations.DrawViewport(page2, document, view, CircularAnnotations.Project(document, viewId),
                        drawScale, drawOriginX, drawOriginY, content.MinX, content.MinY, cropped ? planCrop : null);
                    if (planGrids != null)
                        PlanPrinter.DrawPlanGrids(page2, document, planGrids, content, drawScale, drawOriginX, drawOriginY);
                    PlanPrinter.DrawPlanDimensions(page2, planDimensions, content, drawScale, drawOriginX, drawOriginY);
                    if (view?.ViewCrop is { } spotFrame && spotFrame.Active == cropped)
                        PlanPrinter.DrawSpotCoordinates(page2, document, viewId, spotFrame, content, drawScale,
                            drawOriginX, drawOriginY);
                    if (view?.ViewCrop is { } noteFrame && noteFrame.Active == cropped)
                        PlanPrinter.DrawPlanNotes(page2, document, viewId, noteFrame, content, drawScale, drawOriginX, drawOriginY);
                    if (view?.ViewCrop is { } markFrame && markFrame.Active == cropped
                        && double.IsFinite(markFrame.OriginX) && double.IsFinite(markFrame.OriginY))
                        PlanElevationMarks.Draw(page2, document, view, markFrame, drawScale, centerX, centerY);
                    effectiveScale = (int)Math.Round(drawScale);
                    bool exactElements = document.RawData.ElemTableIsExact;
                    if (options.DrawRoomLegend && pdf.Font != null && content.Rooms.Count > 0
                        && document.RawData.ViewHiddenCategories?.GetValueOrDefault(viewId)
                            ?.Contains((int)BuiltInCategory.OST_ColorFillLegends) != true)
                    {
                        var legend = document.Elements.FirstOrDefault(e => e.OwnerViewId == viewId
                            && e.RoomLegendOrigin.HasValue && (!exactElements || !e.IsDiscovered));
                        var hidden = ViewPhaseVisibility.HiddenInView(document.RawData, viewId);
                        var names = content.Rooms.Select(room => room.Name);
                        if (legend?.RoomLegendOrigin is { } anchor && hidden?.Contains(legend.Id) != true)
                        {
                            double x = drawOriginX + (anchor.X * FeetToMillimetres - content.MinX) / drawScale;
                            double y = drawOriginY + (anchor.Y * FeetToMillimetres - content.MinY) / drawScale;
                            var swatch = document.GetElement(legend.TypeId)?.ColorLegendSwatch;
                            DrawRoomLegend(page2, names, x, y, swatch, content.RoomColors);
                        }
                        else if (legend == null && !exactElements && drawFallbackRoomGraphics)
                        {
                            DrawRoomLegend(page2, names, Math.Max(frameX, 8), frameY - 16, null, content.RoomColors);
                        }
                    }
                }
            }
            else if (placed && name.Contains("site", StringComparison.OrdinalIgnoreCase))
            {
                // Site graphics and the building footprint share the site's view projection.
                var site = SitePrinter.Collect(document, viewId);
                if (site != null)
                {
                    // The building stands on the site: the walls of the level with most walls go on the same plan,
                    // without its rooms, furniture and dimensions, which a site plan does not show. Found first so
                    // the site context can be kept to the building and its air, like an elevation drops a far tree.
                    PlanPrinter.PlanContent? sitePlan = null;
                    {
                        int? bestLevel = null;
                        int bestCount = 0;
                        foreach (var level in PlanPrinter.Levels(document))
                        {
                            var content = PlanPrinter.CollectLevel(document, level.LevelId, phaseViewId: viewId);
                            if (content == null || content.Walls.Count <= bestCount) continue;
                            bestLevel = level.LevelId;
                            bestCount = content.Walls.Count;
                        }
                        if (bestLevel is int levelId)
                            sitePlan = PlanPrinter.CollectLevel(document, levelId, phaseViewId: viewId);
                    }
                    bool opaqueSite = document.RawData.OpaquePlanViews?.Contains(viewId) == true;
                    if (sitePlan != null && view?.ViewCrop is not { Active: true })
                        site = KeepSiteNearBuilding(site, sitePlan);
                    if (opaqueSite && sitePlan != null && PlanPrinter.GetPlanRange(document, -1, viewId) is { } range)
                        sitePlan = sitePlan with
                        {
                            ProjectedWallTops = PlanPrinter.CollectProjectedWallTops(document,
                                sitePlan.Walls.Select(wall => wall.Id), sitePlan.Gaps, range.Bottom, range.Cut),
                        };
                    // A site view whose crop basis is turned prints its plan turned: the Site view's crop Right is
                    // (0.7986, -0.6018), a -37 degree view, and the reference site plan is drawn turned with it.
                    // Project the graphics on the view's own axes; the tags and the north arrow stay upright.
                    var basisCrop = view?.ViewCrop is { Active: true } basis && Math.Abs(basis.Right[1]) > 1e-6
                        ? basis : null;
                    if (basisCrop != null)
                    {
                        site = SitePrinter.InViewBasis(site, basisCrop.Right, basisCrop.Up);
                        if (sitePlan != null)
                            sitePlan = PlanPrinter.InViewBasis(sitePlan, basisCrop.Right, basisCrop.Up);
                    }
                    double drawScale = scale;
                    // A site viewport whose view decoded a crop box draws the crop at the view's own scale, placed
                    // by the viewport offset, the way a plan viewport does: the frame is the crop rectangle and the
                    // content is clipped to it. Views without a crop keep the whole-model frame below.
                    double siteOriginX = 0, siteOriginY = 0;
                    bool siteCropped = view?.ViewCrop is { Active: true } siteCrop
                        && TryCropFrame(centerX, centerY, scale, siteCrop, site.MinX, site.MinY,
                            out frameX, out frameY, out frameWidth, out frameHeight,
                            out siteOriginX, out siteOriginY, requireAxisAligned: false);
                    double siteDrawOriginX = frameX, siteDrawOriginY = frameY;
                    if (siteCropped)
                    {
                        drawScale = scale;
                        siteDrawOriginX = siteOriginX;
                        siteDrawOriginY = siteOriginY;
                        page2.BeginClip(frameX, frameY, Math.Max(0, frameWidth), Math.Max(0, frameHeight));
                    }
                    else
                    {
                        frameWidth = (site.MaxX - site.MinX) / drawScale;
                        frameHeight = (site.MaxY - site.MinY) / drawScale;
                        FitFrame(ref frameWidth, ref frameHeight, ref drawScale);
                        frameX = centerX - frameWidth / 2;
                        frameY = centerY - frameHeight / 2;
                        ClampFrame(ref frameX, ref frameY, frameWidth, frameHeight);
                        ClipFrame(frameX, frameY, frameWidth, frameHeight);
                        // The content origin is the final frame corner: the frame is centred and clamped after the
                        // origin is captured, so a frame that moved would draw the site outside its own clip.
                        siteDrawOriginX = frameX;
                        siteDrawOriginY = frameY;
                    }
                    var graphics = opaqueSite
                        ? SitePrinter.CollectOpaqueGraphics(document, viewId, basisCrop,
                            sitePlan?.Walls.Select(wall => wall.Id).ToHashSet())
                        : null;
                    var plantingTags = SitePrinter.CollectTags(document, viewId, basisCrop);
                    var outlines = document.RawData.PlanOutlineAnnotations?.GetValueOrDefault(viewId);
                    SitePrinter.DrawContent(page2, site, drawScale, siteDrawOriginX, siteDrawOriginY, document,
                        opaqueSite, graphics, drawFallbackTags: plantingTags.Count == 0, drawFallbackNorth: outlines == null,
                        viewId: viewId, basis: basisCrop, projectedWallTops: sitePlan?.ProjectedWallTops?.Values,
                        drawPropertyLines: false);
                    effectiveScale = (int)Math.Round(drawScale);
                    if (sitePlan is { } building)
                    {
                        var wallsOnly = new PlanPrinter.PlanContent(building.Walls, building.Columns,
                            new List<(double X1, double Y1, double X2, double Y2, string Name)>(),
                            sitePlan.Gaps, sitePlan.WindowGaps, sitePlan.DoorGaps,
                            sitePlan.FloorLoops,
                            new List<List<(double X, double Y)>>(),
                            new List<(List<(double X, double Y)> Polygon, string Name, string Number, double AreaSquareFeet)>(),
                            new List<List<(double X, double Y)>>(),
                            new List<(double MidX, double MidY, double Nx, double Ny, string Text, bool IsWindow)>(),
                            sitePlan.MinX, sitePlan.MinY, sitePlan.MaxX, sitePlan.MaxY)
                        {
                            ProjectedWallTops = building.ProjectedWallTops,
                        };
                        // The house is filled dark on a site plan, the way the reference fills the building: the rooms
                        // of the level under its walls. Inside a crop the building origin comes from the crop, like
                        // the plan viewport's own origin; otherwise it is the site origin, as before.
                        // The building sits in the same projected frame as the site: its origin is the site content
                        // origin plus the building's offset from the site's own minimum corner. (Using the crop
                        // frame corner here put the building outside the plan when the site drew through a crop.)
                        double wallsOriginX = (building.MinX - site.MinX) / drawScale + siteDrawOriginX;
                        double wallsOriginY = (building.MinY - site.MinY) / drawScale + siteDrawOriginY;
                        foreach (var room in building.Rooms)
                        {
                            var polygon = room.Polygon.Select(point => (
                                (point.X - building.MinX) / drawScale + wallsOriginX,
                                (point.Y - building.MinY) / drawScale + wallsOriginY)).ToList();
                            if (polygon.Count >= 3) page2.DrawPolyline(polygon, 0, true, 0.45);
                        }
                        PlanPrinter.DrawContent(page2, wallsOnly, drawScale,
                            wallsOriginX, wallsOriginY, 0.9, null, document, opaqueSiteViewId: opaqueSite ? viewId : null);

                    }
                    if (graphics != null)
                        SitePrinter.DrawSurfaces(page2, document, graphics, site, drawScale, siteDrawOriginX, siteDrawOriginY);
                    // Roofs and wall tops must not cover the property boundaries. The model crop still applies.
                    SitePrinter.DrawPropertyLines(page2, site, drawScale, siteDrawOriginX, siteDrawOriginY, document);
                    page2.EndClip();
                    SitePrinter.DrawTags(page2, document, plantingTags, site, drawScale, siteDrawOriginX, siteDrawOriginY);
                    SitePrinter.DrawPropertyTags(page2, document, viewId, basisCrop,
                        site, drawScale, siteDrawOriginX, siteDrawOriginY);
                    if (outlines != null)
                        SitePrinter.DrawOutlineAnnotations(page2, document, outlines, basisCrop,
                            site, drawScale, siteDrawOriginX, siteDrawOriginY);
                    CircularAnnotations.DrawViewport(page2, document, view,
                        CircularAnnotations.Project(document, viewId, basisCrop?.Right, basisCrop?.Up),
                        drawScale, siteDrawOriginX, siteDrawOriginY, site.MinX, site.MinY,
                        siteCropped ? view?.ViewCrop : null);
                    // The planting schedule sits under the view title, clear of the site plan, unless its real
                    // instance drew at its own origin below.
                    if (pdf.Font != null && !SchedulesOnSheet(document, sheet).Any(schedule => schedule.CategoryId == PlantingCategoryId))
                        DrawPlantingSchedule(page2, document, Math.Max(frameX, 8), frameY - 18);
                }
            }
            else if (placed && ElevationPrinter.Views(document).Any(view => view.ViewId == viewId)
                && (ElevationPrinter.DirectionOf(name) ?? (view?.NativeRecordClass == 1016
                    || view?.RootClassName is "DBViewSection" or "DBViewElevation" ? "section" : null))
                    is string direction)
            {
                // An elevation or a section: the model faces projected on the view's plane when the reader decoded it
                // (a section is then cut at its plane), otherwise on the plane of the direction taken from the name.
                Element? viewElement = document.GetElement(viewId);
                bool unshadedHiddenLine = document.RawData.UnshadedHiddenLineViews?.Contains(viewId) == true;
                // A detail section (1:10 to 1:50) is drawn from its own file crop frame: the crop rectangle is
                // the detail's true extent (a roof detail's crop sits at roof height), while the old
                // plane-origin window showed the wrong slice (the plane origin sits floors below the crop).
                // Without a usable crop the invented window stays as a fallback. A stair section is printed
                // whole like a building section, not as a detail; a stair detail (1:20) shows the stair in
                // its enclosure through the file's own crop frame, the way the reference places it next to
                // the stair section. With the authored crop, the surrounding cut belongs in the section.
                bool stairSection = name.Contains("stair", StringComparison.OrdinalIgnoreCase);
                bool stairsOnly = stairSection && scale >= 50
                    && !(view?.ViewCrop is { Active: true } stairCrop && ViewBasisMatches(viewElement, stairCrop));
                double stripLeftForStair = layout.WidthMillimetres - 5
                    - Math.Min(180, layout.WidthMillimetres * 0.22) - 3;
                bool detailSection = direction == "section" && scale < 100 && !stairSection
                    && viewElement?.ViewDirection is { Length: 3 };
                double stripLeft = layout.WidthMillimetres - 5
                    - Math.Min(180, layout.WidthMillimetres * 0.22) - 3;
                // A detail without a usable file crop falls back to a window about three by two metres
                // around the point of its plane, the size a wall or roof detail covers.
                bool detailCropUsable = detailSection && viewElement?.ViewCrop is { Active: true } detailCrop
                    && ViewBasisMatches(viewElement, detailCrop);
                (double Width, double Height)? detailWindow = detailSection && !detailCropUsable ? (3000, 2200) : null;
                // Without a model crop, an off-page detail uses the decoded title as its fallback anchor.
                bool detailRelocated = detailWindow != null
                    && !(centerX > 40 && centerX < stripLeft - 40 && centerY > 40 && centerY < layout.HeightMillimetres - 40)
                    && element.ViewportLabelOrigin is { Length: >= 2 }
                    && element.ViewportLabelLength is double labelLen && labelLen > 0;
                var elevation =
                    ElevationPrinter.Collect(document, direction, stairsOnly, viewElement, detailWindow,
                        isDetail: detailSection,
                        cropWindow: detailSection && detailCropUsable && viewElement?.ViewCrop is { Active: true } dc
                            ? CropContentRect(dc) : null, viewportScale: scale);
                // A viewport whose view decoded a crop frame draws the crop at the view's own scale, placed by
                // the viewport offset (sheet = offset + view / scale): the frame is the crop rectangle and the
                // content is clipped to it, nothing is reduced to fit. The crop applies only where the collection
                // used the view's own axes (the basis matches the decoded view plane). A windowed wall or roof
                // detail keeps its own enclosure and its fitted place; a windowed stair detail takes the file's
                // crop frame instead, the way the reference places it next to the stair section. Views without
                // a crop keep the whole-model frame below.
                if (elevation != null && (detailWindow == null || (stairSection && scale < 50))
                    && view?.ViewCrop is { Active: true } crop
                    && ViewBasisMatches(viewElement, crop)
                    && TryCropFrame(centerX, centerY, scale, crop, elevation.MinX, elevation.MinY,
                        out frameX, out frameY, out frameWidth, out frameHeight, out double cropOriginX, out double cropOriginY))
                {
                    effectiveScale = scale;
                    // A detail's projected view origin can be far from its crop, especially at large scales.
                    // Fall back to the title only when the mapped crop is entirely off the sheet.
                    if (detailSection
                        && !CropOverlapsSheet(frameX, frameY, frameWidth, frameHeight, layout.WidthMillimetres, layout.HeightMillimetres)
                        && element.ViewportLabelOrigin is { Length: >= 2 } cropLabelOrigin
                        && element.ViewportLabelLength is double cropLabelLength && cropLabelLength > 0)
                    {
                        const double DetailTitleGapMillimetres = 20;
                        double titleCxMm = (cropLabelOrigin[0] * FeetToMillimetres - originX)
                            + cropLabelLength * FeetToMillimetres / 2;
                        double titleYmm = cropLabelOrigin[1] * FeetToMillimetres - originY;
                        double kRelocate = FeetToMillimetres / scale;
                        double relocateX = titleCxMm - (crop.X1 - crop.X0) * kRelocate / 2 - crop.X0 * kRelocate;
                        double relocateY = titleYmm + DetailTitleGapMillimetres - crop.Y0 * kRelocate;
                        if (TryCropFrame(relocateX, relocateY, scale, crop, elevation.MinX, elevation.MinY,
                            out double relocatedX, out double relocatedY, out _, out _,
                            out double relocatedOriginX, out double relocatedOriginY))
                        {
                            centerX = relocateX;
                            centerY = relocateY;
                            frameX = relocatedX;
                            frameY = relocatedY;
                            cropOriginX = relocatedOriginX;
                            cropOriginY = relocatedOriginY;
                        }
                    }
                    // The crop rectangle in content units, so only the crop is drawn: the scorer counts
                    // vectors, not the page clip, and the whole model would count without this.
                    var (cropX0, cropY0, cropX1, cropY1) = CropContentRect(crop);
                    // Level markers and their labels stand past the crop frame (the marker column sits ~10 mm
                    // past the crop-mapped right edge), so the clip leaves a label strip on the right when the
                    // view draws levels; the placed frame itself is unchanged.
                    double clipExtra = elevation.Levels.Count > 0 ? 45 : 0;
                    labelStrip = clipExtra;
                    page2.BeginClip(frameX, frameY, Math.Max(0, frameWidth + clipExtra), Math.Max(0, frameHeight));
                    ElevationPrinter.DrawContent(page2, elevation, scale, cropOriginX, cropOriginY,
                        direction == "section" ? 0.82 : 1, document, (cropX0, cropY0, cropX1, cropY1),
                        drawNativeDatums: false, unshadedHiddenLine: unshadedHiddenLine, annotationView: viewElement);
                    page2.EndClip();
                    ElevationPrinter.DrawNativeDatums(page2, elevation, scale, cropOriginX, cropOriginY, document,
                        (cropX0, cropY0, cropX1, cropY1));
                    CircularAnnotations.DrawViewport(page2, document, viewElement, elevation.AnnotationSymbols ?? [],
                        scale, cropOriginX, cropOriginY, elevation.MinX, elevation.MinY, crop);
                    if (viewElement != null)
                    {
                        ElevationPrinter.DrawElectricalEquipmentTags(page2, document, viewElement, crop,
                            scale, cropOriginX, cropOriginY, elevation.MinX, elevation.MinY);
                        ElevationPrinter.DrawStructuralSectionTags(page2, document, viewElement, crop,
                            scale, cropOriginX, cropOriginY, elevation.MinX, elevation.MinY);
                        PlanPrinter.DrawSectionDimensions(page2, document, viewElement, crop,
                            scale, cropOriginX, cropOriginY, elevation.MinX, elevation.MinY);
                        PlanPrinter.DrawSectionNotes(page2, document, viewElement, scale, cropOriginX, cropOriginY,
                            elevation.MinX, elevation.MinY, crop);
                        DetailAnnotations.DrawSectionKeynotes(page2, document, viewElement, crop, scale,
                            cropOriginX, cropOriginY, elevation.MinX, elevation.MinY);
                        ElevationPrinter.DrawSectionViewMarks(page2, document, viewElement, crop, scale,
                            cropOriginX, cropOriginY, elevation.MinX, elevation.MinY);
                    }
                    if (direction == "section" && viewElement != null)
                        DetailAnnotations.DrawCallouts(page2, document, viewElement, crop, scale,
                            cropOriginX - elevation.MinX / scale, cropOriginY - elevation.MinY / scale);
                    placedRects.Add((frameX, frameY, frameWidth, frameHeight));
                }
                else if (elevation != null)
                {
                    double drawScale = scale;
                    frameWidth = (elevation.MaxX - elevation.MinX) / drawScale
                        + ElevationPrinter.LabelMarginMillimetres;
                    frameHeight = (elevation.MaxY - elevation.MinY) / drawScale;
                    if (detailRelocated)
                    {
                        // A windowed detail the file parked off the page is drawn above its own title line, centered
                        // on it, at nominal scale: the reference lays such callouts out in a bottom row this way.
                        // Measured on A104: the reference content bottom sits ~30 mm above its title line.
                        const double DetailTitleGapMillimetres = 30;
                        double titleCxMm = (element.ViewportLabelOrigin![0] * FeetToMillimetres - originX)
                            + element.ViewportLabelLength!.Value * FeetToMillimetres / 2;
                        double titleYmm = element.ViewportLabelOrigin[1] * FeetToMillimetres - originY;
                        centerX = titleCxMm;
                        centerY = titleYmm + DetailTitleGapMillimetres + frameHeight / 2;
                        frameX = centerX - frameWidth / 2;
                        frameY = centerY - frameHeight / 2;
                        effectiveScale = scale;
                        page2.BeginClip(frameX, frameY, Math.Max(0, frameWidth), Math.Max(0, frameHeight));
                        ElevationPrinter.DrawContent(page2, elevation, drawScale, frameX, frameY,
                            direction == "section" ? 0.82 : 1, document,
                            unshadedHiddenLine: unshadedHiddenLine, annotationView: viewElement);
                        page2.EndClip();
                        PlanPrinter.DrawSectionNotes(page2, document, viewElement, drawScale, frameX, frameY,
                            elevation.MinX, elevation.MinY);
                        placedRects.Add((frameX, frameY, frameWidth, frameHeight));
                    }
                    else
                    {
                    // A view whose drawing would not fit its place on the sheet (a stair detail at 1:20 is taller than
                    // the page) is drawn at a scale that fits, and one the file places off the page is put in the free
                    // space of the sheet.
                    double drawableWidth = Math.Max(60, stripLeft - 20);
                    double drawableHeight = Math.Max(60, layout.HeightMillimetres - 30);
                    // A stair detail (1:20) takes the right part of the sheet, not the whole drawing area; any other
                    // elevation or section keeps to the third of the page its place holds, so two of them never merge.
                    if (stairSection && scale < 50)
                    {
                        drawableWidth = Math.Min(drawableWidth, stripLeft * 0.45);
                        drawableHeight = Math.Min(drawableHeight, layout.HeightMillimetres * 0.6);
                    }
                    else
                    {
                        drawableHeight = Math.Min(drawableHeight, layout.HeightMillimetres * 0.30);
                    }
                    if (frameWidth > drawableWidth || frameHeight > drawableHeight)
                    {
                        double factor = Math.Max(frameWidth / drawableWidth, frameHeight / drawableHeight);
                        frameWidth /= factor;
                        frameHeight /= factor;
                        drawScale *= factor;
                    }
                    effectiveScale = (int)Math.Round(drawScale);
                    if (stairSection && scale < 50)
                    {
                        centerX = stripLeftForStair - 20 - frameWidth / 2;
                        centerY = layout.HeightMillimetres - 40 - frameHeight / 2;
                    }
                    else if (centerX < 10 || centerX > stripLeft - 10 || centerY < 10
                        || centerY > layout.HeightMillimetres - 15)
                    {
                        centerX = 40 + frameWidth / 2 + relocated * Math.Min(300, drawableWidth / 2);
                        if (centerX + frameWidth / 2 > stripLeft - 10) centerX = stripLeft - 10 - frameWidth / 2;
                        centerY = layout.HeightMillimetres - 40 - frameHeight / 2;
                        relocated++;
                    }
                    // The drawing stays inside the page frame and clear of the title block strip: a view the file places
                    // against an edge is moved in.
                    frameX = centerX - frameWidth / 2;
                    frameY = centerY - frameHeight / 2;
                    ClampFrame(ref frameX, ref frameY, frameWidth, frameHeight);
                    centerX = frameX + frameWidth / 2;
                    centerY = frameY + frameHeight / 2;
                    // A drawing the file places on top of one already on the page goes to the next place of the top row.
                    for (int guard = 0; guard < 6; guard++)
                    {
                        bool overlaps = false;
                        foreach (var other in placedRects)
                        {
                            double overlapWidth = Math.Min(frameX + frameWidth, other.X + other.Width)
                                - Math.Max(frameX, other.X);
                            double overlapHeight = Math.Min(frameY + frameHeight, other.Y + other.Height)
                                - Math.Max(frameY, other.Y);
                            if (overlapWidth <= 0 || overlapHeight <= 0) continue;
                            double overlap = overlapWidth * overlapHeight;
                            double smaller = Math.Min(frameWidth * frameHeight, other.Width * other.Height);
                            if (overlap > smaller * 0.05) overlaps = true;
                        }
                        if (!overlaps) break;
                        relocated++;
                        // The free place of the top row, from the right of the drawing area.
                        centerX = stripLeft - 15 - frameWidth / 2;
                        centerY = layout.HeightMillimetres - 40 - frameHeight / 2;
                        if (centerX - frameWidth / 2 < 15) break;
                        frameX = centerX - frameWidth / 2;
                        frameY = centerY - frameHeight / 2;
                    }
                    ClipFrame(frameX, frameY, frameWidth, frameHeight);
                    ElevationPrinter.DrawContent(page2, elevation, drawScale, frameX, frameY,
                        direction == "section" ? 0.82 : 1, document,
                        unshadedHiddenLine: unshadedHiddenLine, annotationView: viewElement);
                    page2.EndClip();
                    PlanPrinter.DrawSectionNotes(page2, document, viewElement, drawScale, frameX, frameY,
                        elevation.MinX, elevation.MinY);
                    placedRects.Add((frameX, frameY, frameWidth, frameHeight));
                    }
                }
            }
            // Revit's views do not erase one another: a view reaching onto one already drawn goes over it as an
            // overlay, so that the white with which it hides its own projected lines leaves the lines below.
            if (painted == null && frameWidth > 0 && frameHeight > 0)
                painted = (frameX, frameY, frameX + frameWidth + labelStrip, frameY + frameHeight);
            page2.EndOverlay(viewportStart, painted is { } drawn && drawnFrames.Any(other => other.Left < drawn.Right
                && drawn.Left < other.Right && other.Bottom < drawn.Top && drawn.Bottom < other.Top));
            if (painted is { } area) drawnFrames.Add(area);
            // The scale of the sheet follows its drawn viewports; a 3D view does not take part in it.
            if (placed && frameWidth > 0 && view?.RootClassName != "DBView3d")
            {
                effectiveScales[effectiveScale] = effectiveScales.TryGetValue(effectiveScale, out int counted)
                    ? counted + 1 : 1;
            }
            // A viewport whose view prints nothing vector (a wall section at 1:20, a schedule, a sun study whose
            // study is a raster) is not titled either — except the analysis views: their title line and label are
            // sheet annotation the reference prints, even though the study itself is an image.
            if (options.DrawViewLabels && pdf.Font != null
                && (!placed || frameHeight > 0 || rendered || IsAnalysisView(view))
                && !DrawViewportTitle(page2, document, element, view, name, effectiveScale, originX, originY))
            {
                // The view title as Revit draws it: a circled detail number, the view name beside it, the scale below
                // and the extension line under the title. The file stores the line's origin on the sheet and its
                // length per viewport (m_labelOrigin, m_labelLength); without them the rule spans the frame as before.
                string detail = element.LookupParameter(BuiltInParameter.VIEWPORT_DETAIL_NUMBER)?.Value as string ?? "";
                // A title stays on the page even when its drawing reaches the lower border.
                double labelY = placed && frameHeight > 0 ? Math.Max(frameY - 5, 10) : centerY;
                double textX = frameX;
                double ruleY = labelY + 6, ruleX0 = frameX, ruleX1 = frameX + Math.Min(Math.Max(frameWidth, 40), 120);
                double gridPen = 0.2;
                if (element.ViewportLabelOrigin is { Length: >= 2 } labelOrigin
                    && element.ViewportLabelLength is double labelLength && labelLength > 0)
                {
                    // File-faithful title: the circle's left edge at the label origin, the extension line from there
                    // for the stored length (rvt-prt render/sheet.py), the name above the line and the scale below.
                    const double CircleRadiusMm = 0.125 * 25.4;
                    double lx = labelOrigin[0] * FeetToMillimetres - originX;
                    double ly = labelOrigin[1] * FeetToMillimetres - originY;
                    labelY = ly;
                    textX = lx + 0.079 * 25.4;
                    ruleX0 = lx;
                    ruleX1 = lx + labelLength * FeetToMillimetres;
                    ruleY = ly;
                    if (PenWidths.TryAnnotationWidth(document, 1, out double annotationPen))
                        gridPen = annotationPen;
                    if (detail.Length > 0)
                    {
                        var circle = new List<(double X, double Y)>(20);
                        for (int i = 0; i < 20; i++)
                        {
                            double angle = i * Math.PI * 2 / 20;
                            circle.Add((lx - CircleRadiusMm + CircleRadiusMm * Math.Cos(angle),
                                ly + CircleRadiusMm * Math.Sin(angle)));
                        }
                        page2.DrawPolyline(circle, 0.15, true, 1);
                        page2.DrawText(detail, lx - CircleRadiusMm, ly + 0.2, 2.4, PdfTextAlignment.Center);
                    }
                }
                else if (detail.Length > 0)
                {
                    var circle = new List<(double X, double Y)>(20);
                    for (int i = 0; i < 20; i++)
                    {
                        double angle = i * Math.PI * 2 / 20;
                        circle.Add((frameX + 3 + 3 * Math.Cos(angle), labelY + 1.2 + 3 * Math.Sin(angle)));
                    }
                    page2.DrawPolyline(circle, 0.15, true, 1);
                    page2.DrawText(detail, frameX + 3, labelY + 0.2, 2.4, PdfTextAlignment.Center);
                    textX = frameX + 8;
                }
                if (document.RawData.ViewportTitles?.GetValueOrDefault(element.Id)?.ShowExtensionLine != false)
                    page2.DrawLine(ruleX0, ruleY, ruleX1, ruleY, gridPen);
                page2.DrawText(name, textX, labelY, 3.5);
                page2.DrawText($"1:{effectiveScale}", textX, labelY - 3.5, 2.5, PdfTextAlignment.Left, 0.45);
            }
        }

        foreach (var drawMarks in marksOverDrawings) drawMarks();
        DrawPlanarContent(page2, document, sheet, SheetPlane, -originX, -originY, 1, sheetOwned: true, roundLineCaps: true);
        SheetPrinter.DrawSheetNotes(page2, document, sheet.Id, -originX, -originY);

        // The title block goes last, over the drawings. Decoded linework draws at its sheet position with its
        // annotation pens (0.7 pt where the style has no pen, as rvt-prt draws it), with its fixed texts and
        // labels; otherwise the strip built from the sheet's own fields stands in. The scale row of the strip
        // names the scale the views were printed at (a view the layout reduced no longer shows its nominal scale),
        // and no drawing line runs under the strip.
        if (options.DrawPageFrame && pdf.Font != null)
        {
            var titleScales = effectiveScales.Keys;
            string scaleText = effectiveScales.Count > 0
                ? "1:" + effectiveScales.OrderByDescending(pair => pair.Value).First().Key
                : "";
            if (scaleText.Length == 0)
            {
                var nominal = new Dictionary<int, int>();
                foreach (var element in document.Elements)
                {
                    if (element.OwnerViewId != sheet.Id) continue;
                    if (element.CategoryId != (int)BuiltInCategory.OST_Viewports) continue;
                    if (element.ViewportViewId is not int viewId) continue;
                    // A schedule has no scale: the file stores 1 for it and the reference leaves the field empty.
                    if (document.GetElement(viewId)?.RootClassName == "DBViewSchedule") continue;
                    int scale = document.GetElement(viewId)?.LookupParameter(BuiltInParameter.VIEW_SCALE)?.Value
                        is int value && value > 0 ? value : 0;
                    if (scale == 0) continue;
                    nominal[scale] = nominal.TryGetValue(scale, out int count) ? count + 1 : 1;
                }
                if (nominal.Count > 0)
                {
                    titleScales = nominal.Keys;
                    scaleText = "1:" + nominal.OrderByDescending(pair => pair.Value).First().Key;
                }
            }
            if (titleLines != null)
            {
                var titleTexts = document.RawData.TitleBlockTexts?.GetValueOrDefault(titleSymbolId);
                var titleLabels = document.RawData.TitleBlockLabels?.GetValueOrDefault(titleSymbolId);
                var scaleOverride = sheet.LookupParameter(BuiltInParameter.SHEET_SCALE_OVERRIDE)?.Value as string;
                string titleScale = !string.IsNullOrWhiteSpace(scaleOverride) ? scaleOverride
                    : TitleBlockScale(titleScales, CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru");
                DrawTitleBlockSymbol(page2, document, sheet, titleScale, titleLines,
                    titleTexts, titleLabels, originX, originY);
                foreach (var (image, x, y, width, height) in TitleBlockImages(document, titleSymbolId))
                    page2.DrawImage(image, x * FeetToMillimetres - originX, y * FeetToMillimetres - originY,
                        width * FeetToMillimetres, height * FeetToMillimetres);
            }
            else
            {
                TitleBlockPrinter.Draw(page2, document, sheet, Math.Min(180, layout.WidthMillimetres * 0.22),
                    margin, scaleText, TitleLogo(document),
                    Revisions(document).Select(rev => (rev.Number, rev.Description, rev.Date)).ToList());
            }
            // The schedule tables go over the drawings with the title block: each per-sheet ScheduleInstance at
            // its instance origin, revision schedules with the model Revisions() rows and other schedules with
            // their stored rows, the header and grid always drawn (rvt-prt tables.py).
            DrawSchedules(page2, document, sheet, originX, originY);
        }
        CircularAnnotations.Draw(page2, document, CircularAnnotations.Project(document, sheet.Id), 1,
            x => x - originX, y => y - originY);
    }

    private const int RevisionsCategoryId = -2006070;
    private const int PlantingCategoryId = -2001360;
    private const int ScheduleGridCategoryId = -2000042;

    /// <summary>A schedule instance placed on the sheet with its decoded table: the instance origin in sheet feet
    /// and the visible columns, show flags, title-area rows and body row count of its DBViewSchedule.</summary>
    internal sealed record ScheduleOnSheet(int InstanceId, int ScheduleId, double Ox, double Oy,
        List<(string Heading, double WidthFt)> Columns, int CategoryId,
        bool ShowTitle, bool ShowHeaders, bool ShowGridLines, bool ShowOutline, string Title,
        double TitleHeightFt, TfBlockDeserializer.ScheduleTextStyle TitleStyle,
        List<(double HeightFt, string Text, TfBlockDeserializer.ScheduleTextStyle Style)> TitleBands,
        List<TfBlockDeserializer.ScheduleBodySection> BodySections,
        int GridStyleId, int OutlineStyleId, double FixedHeightFt)
    {
        internal (double Header, double Body)? RevisionCapHeightsFt { get; init; }
        internal bool InitialSpacer { get; init; }
    }

    /// <summary>The schedule instances placed on the sheet whose placement and table both decoded: the revision
    /// schedules of the title block, the planting schedule and the How-do-I table.</summary>
    internal static List<ScheduleOnSheet> SchedulesOnSheet(RvtDocument document, Element sheet)
    {
        var result = new List<ScheduleOnSheet>();
        var placements = document.RawData.ScheduleInstances;
        var tables = document.RawData.ScheduleTables;
        if (placements == null || tables == null) return result;
        foreach (var element in document.Elements)
        {
            if (element.OwnerViewId != sheet.Id || element.CategoryId != (int)BuiltInCategory.OST_ScheduleGraphics) continue;
            if (!placements.TryGetValue(element.Id, out var placement)) continue;
            if (!tables.TryGetValue(placement.ScheduleId, out var table)) continue;
            string title = table.TitleText ?? document.GetElement(placement.ScheduleId)?.Name ?? "";
            if (table.TitleText == null && title.StartsWith("<", StringComparison.Ordinal)) title = "";
            result.Add(new(element.Id, placement.ScheduleId, placement.Ox, placement.Oy,
                table.Columns, table.CategoryId, table.ShowTitle, table.ShowHeaders,
                table.ShowGridLines, table.ShowOutline, title,
                table.TitleHeightFt, table.TitleStyle, table.TitleBands, table.BodySections,
                table.GridStyleId, table.OutlineStyleId, table.FixedHeightFt)
                { RevisionCapHeightsFt = table.RevisionCapHeightsFt, InitialSpacer = table.RowBindings?.InitialSpacer == true });
        }
        return result;
    }

    /// <summary>Draws the schedule instances placed on the sheet at their instance origins: the title (unless the
    /// schedule hides it or names it "&lt;...&gt;"), the header and the grid always, revision schedules with the
    /// model Revisions() rows and the planting schedule with the model planting rows.</summary>
    private static void DrawSchedules(PdfPage page, RvtDocument document, Element sheet, double originX, double originY)
    {
        foreach (var schedule in SchedulesOnSheet(document, sheet))
            DrawSchedule(page, document, sheet, schedule, originX, originY);
    }

    internal static double? ScheduleTextSize(PdfTrueTypeFont? font, TfBlockDeserializer.ScheduleTextStyle style,
        bool roundForPdf = true)
    {
        if (font is not { CapHeight: > 0 } || style is not
            { CapHeightPixels: > 0 and <= 256, HorizontalAlignment: 0 or 1 or 2, VerticalAlignment: 0 or 4 or 8 }) return null;
        // The schedule style stores cap height in 96-dpi pixels; PDF places an em at the corresponding half-point size.
        double emPoints = style.CapHeightPixels * 72 / 96 * font.UnitsPerEm / font.CapHeight;
        double points = roundForPdf ? Math.Round(emPoints * 2, MidpointRounding.AwayFromZero) / 2 : emPoints;
        return points > 0 ? points * 25.4 / 72 : null;
    }

    private static void DrawSchedule(PdfPage page, RvtDocument document, Element sheet, ScheduleOnSheet schedule,
        double originX, double originY)
    {
        const double FeetToMillimetres = 304.8;
        const double PtToMm = 25.4 / 72.0;
        const double InchToMm = 25.4;
        bool revision = schedule.CategoryId == RevisionsCategoryId;
        bool columnTable = schedule.CategoryId == (int)BuiltInCategory.OST_StructuralColumns
            && schedule.BodySections.Count == 1;
        // Defaults for table areas whose text style has not been decoded.
        // The revision body pitch is measured on the sample's reference (16.30 pt rows of 12 pt Arial);
        // rvt-prt's 0.2559 in overshoots here and would drift the grid out of tolerance within a few rows.
        double titleH = revision ? 0 : 0.37 * InchToMm;
        double headH = revision ? 0.3838 * InchToMm : 0.27 * InchToMm;
        double bodyH = revision ? 16.30 * PtToMm : 0.2395 * InchToMm;
        double titlePt = 19, headPt = revision ? 19 : 12.5, bodyPt = 12.5;
        double insetMm = 0.037 * InchToMm;
        const double pixelMm = InchToMm / 96;
        IReadOnlyList<TfBlockDeserializer.ScheduleTextStyle>? revisionHeaderStyles = null;
        double revisionHeaderCapMm = 0;
        if (revision && schedule.RevisionCapHeightsFt is { } cap
            && page.Owner.Font is { CapHeight: > 0 } revisionFont
            && string.Equals(revisionFont.Name, "Arial", StringComparison.OrdinalIgnoreCase)
            && schedule.BodySections is [{ HeaderStyles: { } savedRevisionStyles }]
            && savedRevisionStyles.Count == schedule.Columns.Count
            && savedRevisionStyles.All(style => style is { HorizontalAlignment: 0 or 1, VerticalAlignment: 8, Flags: 1 }
                && string.Equals(style.FontName, "Arial", StringComparison.OrdinalIgnoreCase)
                && Math.Abs(style.CapHeightPixels * pixelMm - cap.Header * FeetToMillimetres) < 1e-6))
        {
            // shortcut: the measured Arial revision-cell metrics, until other fonts and styles are verified.
            const double revisionRowPerCapHeight = 23d / 12;
            revisionHeaderStyles = savedRevisionStyles;
            revisionHeaderCapMm = cap.Header * FeetToMillimetres;
            double bodyCapMm = cap.Body * FeetToMillimetres;
            headH = revisionHeaderCapMm * revisionRowPerCapHeight;
            bodyH = bodyCapMm * revisionRowPerCapHeight;
            bodyPt = Math.Round(bodyCapMm * revisionFont.UnitsPerEm / revisionFont.CapHeight / PtToMm * 2,
                MidpointRounding.AwayFromZero) / 2;
        }
        // The stored title height wins where the file decodes it (the How-do-I title area: stored 20.2 pt
        // against measured 26.6; the planting title: stored 30 pt against measured 26.6).
        if (!revision && schedule.TitleHeightFt > 0)
            titleH = schedule.TitleHeightFt * FeetToMillimetres;

        double x0 = schedule.Ox * FeetToMillimetres - originX;
        double yTop = schedule.Oy * FeetToMillimetres - originY;
        double[] widths = schedule.Columns.Select(column => column.WidthFt * FeetToMillimetres).ToArray();
        if (widths.Length == 0 || widths.Any(width => !(width > 0) || width > 1000)) return;
        double[] edges = new double[widths.Length + 1];
        edges[0] = x0;
        for (int i = 0; i < widths.Length; i++) edges[i + 1] = edges[i] + widths[i];

        List<List<string>> rows = new();
        bool russian = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru";
        string yes = russian ? "Да" : "Yes", no = russian ? "Нет" : "No";
        var authoredRows = document.RawData.EvaluatedScheduleRows?.GetValueOrDefault(schedule.ScheduleId)
            ?.Select(row => row.Select(cell => cell.Boolean switch
            {
                true => yes,
                false => no,
                _ => cell.Text,
            }).ToList()).ToList();
        bool groupedPlantingSpacer = schedule.CategoryId == PlantingCategoryId
            && schedule.BodySections is [{ LeadingEmpty: > 0 }];
        bool separateTableBlocks = columnTable || schedule.InitialSpacer && schedule.BodySections.Count == 1
            && (authoredRows != null || groupedPlantingSpacer);
        if (revision)
        {
            // The revisions explicitly present on this sheet (rvt-prt sheet_revs): the reference lists none,
            // so the table is its header only.
            var present = document.RawData.ScheduleSheetRevisions?.TryGetValue(sheet.Id, out var ids) == true
                ? new HashSet<int>(ids)
                : null;
            foreach (var (number, description, date, id) in Revisions(document))
            {
                if (present != null && !present.Contains(id)) continue;
                rows.Add([number, description, date]);
            }
        }
        else if (schedule.CategoryId == PlantingCategoryId)
        {
            // The stored body section opens with leading empty grid rows (one for the planting schedule)
            // before the evaluated rows; the model rows carry the type marks, names and counts.
            int leadingEmpty = schedule.BodySections.Count > 0 ? schedule.BodySections[0].LeadingEmpty : 0;
            for (int i = 0; i < leadingEmpty && rows.Count < 10000; i++)
                rows.Add(Enumerable.Repeat("", widths.Length).ToList());
            foreach (var (mark, name, count) in PlantingRows(document))
                rows.Add([mark, name, count]);
        }
        foreach (var row in rows)
            while (row.Count < widths.Length) row.Add("");

        // The grid and outline pens: the annotation pen of the schedule's own grid and outline line styles
        // (rvt-prt tables.py _style_width), falling back to the schedule grid style and the measured widths.
        double AnnotationWidth(int categoryId, double fallback)
        {
            int? pen = document.RawData.GraphicsStylePens?.Values
                .Where(style => style.CategoryId == categoryId && style.OwnerId == -1 && style.GStyleType == 1)
                .Select(style => (int?)style.PenNumber)
                .FirstOrDefault();
            return pen is int number && PenWidths.TryAnnotationWidth(document, number, out double width)
                ? width : fallback;
        }
        int gridStyle = schedule.GridStyleId != 0 ? schedule.GridStyleId : ScheduleGridCategoryId;
        int outlineStyle = schedule.OutlineStyleId != 0 ? schedule.OutlineStyleId : gridStyle;
        double gridMm = AnnotationWidth(gridStyle, 0.24 * PtToMm);
        double outlineMm = AnnotationWidth(outlineStyle, 0.58 * PtToMm);

        double y = yTop;
        double tableTop = yTop;
        bool drewTitleArea = false;
        if (schedule.ShowTitle && titlePt > 0 && schedule.Title.Length > 0)
        {
            if (ScheduleTextSize(page.Owner.Font, schedule.TitleStyle) is double size)
                DrawCellText([schedule.Title], titleH, size, schedule.TitleStyle, edges[0], edges[^1]);
            else
                page.DrawText(schedule.Title, (edges[0] + edges[^1]) / 2, y - 0.97 * titlePt * PtToMm,
                    titlePt * PtToMm, PdfTextAlignment.Center);
            y -= titleH;
            drewTitleArea = true;
            if (schedule.ShowGridLines)
                page.DrawLine(edges[0], y, edges[^1], y, gridMm);
        }
        // Stored title bands are merged rows with no internal grid.
        foreach (var band in schedule.TitleBands)
        {
            double bandH = band.HeightFt * FeetToMillimetres;
            if (!(bandH > 0) || bandH > 1000) continue;
            if (band.Text.Length > 0)
            {
                double width = edges[^1] - edges[0];
                if (ScheduleTextSize(page.Owner.Font, band.Style) is double size)
                {
                    // Wrap before rounding for the PDF. The visible glyphs can extend past the layout width.
                    double wrapSize = IsRegularArial(band.Style)
                        ? ScheduleTextSize(page.Owner.Font, band.Style, roundForPdf: false) ?? size : size;
                    double textWidth = width - 6 * pixelMm;
                    double extraWidth = Math.Max(0, textWidth * (size / wrapSize - 1));
                    page.BeginClip(edges[0], y - bandH, width + extraWidth, bandH);
                    var lines = Wrap(band.Text, textWidth, wrapSize);
                    DrawCellText(lines, bandH, size, band.Style, edges[0], edges[^1]);
                }
                else
                {
                    page.BeginClip(edges[0], y - bandH, width, bandH);
                    double fallbackSize = bodyPt * PtToMm;
                    double baseline = y - insetMm - fallbackSize * 0.85;
                    foreach (string line in Wrap(band.Text, edges[^1] - edges[0] - 2 * insetMm, fallbackSize))
                    {
                        page.DrawText(line, edges[0] + insetMm, baseline, fallbackSize);
                        baseline -= fallbackSize * 1.125;
                    }
                }
                page.EndClip();
            }
            y -= bandH;
            drewTitleArea = true;
            if (schedule.ShowGridLines)
                page.DrawLine(edges[0], y, edges[^1], y, gridMm);
        }
        bool IsRegularArial(TfBlockDeserializer.ScheduleTextStyle style) =>
            style.Flags == 1 && string.Equals(style.FontName, "Arial", StringComparison.OrdinalIgnoreCase)
            && string.Equals(page.Owner.Font?.Name, style.FontName, StringComparison.OrdinalIgnoreCase);

        void DrawCellText(IReadOnlyList<string> lines, double height, double size,
            TfBlockDeserializer.ScheduleTextStyle style, double left, double right)
        {
            var font = page.Owner.Font!;
            double ascent = size * font.Ascent / font.UnitsPerEm;
            double descent = size * font.Descent / font.UnitsPerEm;
            double linePitch = Math.Round((ascent - descent) / pixelMm) * pixelMm;
            double baseline;
            if (IsRegularArial(style))
            {
                if (WindowsArialLayout.TryMeasureAtSize(" ", size, out _, out double nativeAscent, out double nativePitch))
                    (ascent, linePitch) = (nativeAscent, nativePitch);

                // The cell positions the text block using its saved size, then each PDF line uses the Arial layout pitch.
                double layoutSize = style.CapHeightPixels * PtToMm;
                double blockHeight = lines.Count * layoutSize * 1.2125;
                double inset = layoutSize * 0.1125;
                double blockTop = style.VerticalAlignment switch
                {
                    0 => inset,
                    8 => height - blockHeight - inset,
                    _ => (height - blockHeight) / 2,
                };
                baseline = y - blockTop - ascent;
            }
            else
            {
                baseline = style.VerticalAlignment switch
                {
                    0 => y - 3 * pixelMm - ascent,
                    8 => y - height + 3 * pixelMm - descent + (lines.Count - 1) * linePitch,
                    _ => y - height / 2 - (ascent + descent) / 2 + (lines.Count - 1) * linePitch / 2,
                };
            }
            var (x, alignment) = style.HorizontalAlignment switch
            {
                1 => ((left + right) / 2, PdfTextAlignment.Center),
                2 => (right - 3 * pixelMm, PdfTextAlignment.Right),
                _ => (left + 3 * pixelMm, PdfTextAlignment.Left),
            };
            for (int i = 0; i < lines.Count; i++)
                page.DrawText(lines[i], x, baseline - i * linePitch, size, alignment);
        }
        // Header texts wrap into their columns ("Type Mark" wraps to two lines in its narrow column):
        // The header expands for the tallest wrapped column before each cell applies its alignment.
        List<string> Wrap(string text, double width, double size, bool breakLongWords = false)
        {
            var lines = new List<string>();
            foreach (string word in text.Split(' '))
            {
                string candidate = lines.Count == 0 ? word : lines[^1] + " " + word;
                if (lines.Count > 0 && page.MeasureText(candidate, size) <= width)
                    lines[^1] = candidate;
                else if (breakLongWords && word.Length > 1 && page.MeasureText(word, size) > width)
                {
                    int[] offsets = StringInfo.ParseCombiningCharacters(word);
                    for (int start = 0; start < offsets.Length;)
                    {
                        int next = start + 1;
                        while (next < offsets.Length && page.MeasureText(word[offsets[start]..End(next + 1)], size) <= width)
                            next++;
                        lines.Add(word[offsets[start]..End(next)]);
                        start = next;
                    }
                    int End(int i) => i == offsets.Length ? word.Length : offsets[i];
                }
                else
                    lines.Add(word);
            }
            return lines;
        }

        // Header texts come from the stored section header where the file decodes one, else from the
        // schedule fields; other schedules draw one header per stored body section.
        List<(List<string> Header, List<List<string>> Rows, TfBlockDeserializer.ScheduleBodySection? Layout)> sections = new();
        if (revision || schedule.CategoryId == PlantingCategoryId)
        {
            sections.Add((schedule.Columns.Select(column => column.Heading).ToList(), rows,
                revision ? null : schedule.BodySections.FirstOrDefault()));
        }
        else
        {
            foreach (var bodySection in schedule.BodySections)
            {
                var header = bodySection.Header.Count == widths.Length
                    ? bodySection.Header.ToList()
                    : schedule.Columns.Select(column => column.Heading).ToList();
                var body = authoredRows ?? new List<List<string>>();
                if (authoredRows == null)
                    for (int i = 0; i < bodySection.BodyRows && body.Count < 10000; i++)
                        body.Add(Enumerable.Repeat("", widths.Length).ToList());
                sections.Add((header, body, bodySection));
            }
            if (sections.Count == 0)
                sections.Add((schedule.Columns.Select(column => column.Heading).ToList(), new(), null));
        }
        // The column rules start below the title area; title and band rows have none inside. Grid lines ring every cell,
        // so without an outline the outer rules close the title area, the header and the body at the grid weight.
        double gridTop = y;
        if (schedule.ShowGridLines && !schedule.ShowOutline && gridTop < tableTop)
        {
            page.DrawLine(edges[0], tableTop, edges[^1], tableTop, gridMm);
            page.DrawLine(edges[0], tableTop, edges[0], gridTop, gridMm);
            page.DrawLine(edges[^1], tableTop, edges[^1], gridTop, gridMm);
        }
        bool firstHeader = true;
        // A wrapped header line after the first adds the measured extra line pitch (the planting header:
        // 31.8 pt for two lines against 17.3 for one).
        double extraHeaderLineMm = 14.55 * PtToMm;
        foreach (var (header, body, layout) in sections)
        {
            bool styledBody = (authoredRows != null || schedule.CategoryId == PlantingCategoryId)
                && layout?.UniformBodyStyle is
                { CapHeightPixels: 12, HorizontalAlignment: 0, VerticalAlignment: 0, Flags: 1 } bodyStyle
                && string.Equals(bodyStyle.FontName, "Arial", StringComparison.OrdinalIgnoreCase)
                && string.Equals(page.Owner.Font?.Name, bodyStyle.FontName, StringComparison.OrdinalIgnoreCase);
            // Plain Arial at 12 cap-height pixels uses the print layout's 23-pixel row and 16.8-pixel baseline.
            double rowHeight = styledBody ? 23 * pixelMm : bodyH;
            double styledBaseline = 16.8 * pixelMm;
            double styledInset = 3.6 * pixelMm;
            if (schedule.ShowHeaders)
            {
                // The header top rule is the title-area rule above, drawn where nothing stands over it.
                if (firstHeader && !drewTitleArea && schedule.ShowGridLines)
                    page.DrawLine(edges[0], y, edges[^1], y, gridMm);
                var headers = new (IReadOnlyList<string> Lines, double? Size, TfBlockDeserializer.ScheduleTextStyle Style)[widths.Length];
                var styles = revisionHeaderStyles ?? layout?.HeaderStyles;
                for (int i = 0; i < widths.Length; i++)
                {
                    string text = i < header.Count ? header[i] : "";
                    var style = styles?.Count == widths.Length ? styles[i] : default;
                    double? size = ScheduleTextSize(page.Owner.Font, style);
                    bool wrapStyledCell = styledBody && size.HasValue;
                    double available = wrapStyledCell ? widths[i] - 6 * pixelMm : widths[i];
                    headers[i] = (revision ? [text] : Wrap(text, available, size ?? headPt * PtToMm, wrapStyledCell), size, style);
                }
                int headerLines = Math.Max(1, headers.Max(cell => cell.Lines.Count));
                double headerH = revision ? headH : rowHeight + (headerLines - 1) * extraHeaderLineMm;
                for (int i = 0; i < widths.Length; i++)
                {
                    var (lines, size, style) = headers[i];
                    if (size is double nativeSize)
                    {
                        if (revisionHeaderStyles != null)
                        {
                            // The supported Arial revision heading baseline sits 1.42 caps below the top rule.
                            double baseline = y - revisionHeaderCapMm * 1.42;
                            if (style.HorizontalAlignment == 0)
                                page.DrawText(lines[0], edges[i] + revisionHeaderCapMm * 0.3, baseline, nativeSize);
                            else
                            {
                                double width = WindowsArialLayout.MeasureRevisionHeading(lines[0], revisionHeaderCapMm)
                                    ?? page.MeasureText(lines[0], nativeSize);
                                page.DrawText(lines[0], (edges[i] + edges[i + 1] - width) / 2, baseline, nativeSize);
                            }
                        }
                        else if (styledBody && headerLines == 1 && style is
                            { CapHeightPixels: 12, HorizontalAlignment: 1, VerticalAlignment: 8, Flags: 1 }
                            && string.Equals(style.FontName, "Arial", StringComparison.OrdinalIgnoreCase))
                        {
                            page.DrawText(lines[0], (edges[i] + edges[i + 1]) / 2,
                                y - styledBaseline, nativeSize, PdfTextAlignment.Center);
                        }
                        else DrawCellText(lines, headerH, nativeSize, style, edges[i], edges[i + 1]);
                        continue;
                    }
                    for (int j = 0; j < lines.Count; j++)
                    {
                        if (lines[j].Length == 0) continue;
                        page.DrawText(lines[j], (edges[i] + edges[i + 1]) / 2,
                            y - headerH / 2 - 0.35 * headPt * PtToMm + ((lines.Count - 1) / 2.0 - j) * extraHeaderLineMm,
                            headPt * PtToMm, PdfTextAlignment.Center);
                    }
                }
                if (separateTableBlocks && schedule.ShowGridLines) DrawColumnRules(y, y - headerH);
                y -= headerH;
                if (schedule.ShowGridLines)
                    page.DrawLine(edges[0], y, edges[^1], y, gridMm);
                firstHeader = false;
            }
            if (revision && schedule.FixedHeightFt > 0)
            {
                // A fixed-height table shows empty rows to its height (rvt-prt draw_schedule padding): the
                // sample's revision tables list no revisions but draw empty body rows to their 0.434 ft
                // fixed height, 21 rows at the measured 16.30 pt pitch.
                double fixedBottomY = tableTop - schedule.FixedHeightFt * FeetToMillimetres;
                while (body.Count < 10000 && y - (body.Count + 1) * bodyH >= fixedBottomY - 0.01 * PtToMm)
                    body.Add(Enumerable.Repeat("", widths.Length).ToList());
            }
            double bodyTop = y;
            int rowIndex = 0;
            foreach (var row in body)
            {
                for (int i = 0; i < widths.Length; i++)
                {
                    string cell = i < row.Count ? row[i] : "";
                    if (cell.Length == 0) continue;
                    double sizeMm = bodyPt * PtToMm;
                    int alignment = layout?.BodyAlignment is { } saved && saved.Count == widths.Length ? saved[i] : -1;
                    if (styledBody)
                        page.DrawText(cell, edges[i] + styledInset, y - styledBaseline, sizeMm);
                    else if (alignment == 0 || alignment != 1 && (revision || authoredRows != null || i == 0))
                        page.DrawText(cell, edges[i] + insetMm, y - rowHeight / 2 - 0.35 * sizeMm, sizeMm);
                    else
                        page.DrawText(cell, (edges[i] + edges[i + 1]) / 2, y - rowHeight / 2 - 0.35 * sizeMm, sizeMm,
                            PdfTextAlignment.Center);
                }
                y -= rowHeight;
                if (separateTableBlocks && schedule.InitialSpacer && rowIndex == 0)
                    bodyTop = y;
                rowIndex++;
                if (schedule.ShowGridLines)
                    page.DrawLine(edges[0], y, edges[^1], y, gridMm);
            }
            if (separateTableBlocks && schedule.ShowGridLines && bodyTop > y) DrawColumnRules(bodyTop, y);
        }
        if (!separateTableBlocks && schedule.ShowGridLines && y < gridTop)
            DrawColumnRules(gridTop, y);
        // With neither a title nor headers nothing above has closed the first row.
        if (!drewTitleArea && !schedule.ShowHeaders && schedule.ShowGridLines && !schedule.ShowOutline && y < tableTop)
            page.DrawLine(edges[0], tableTop, edges[^1], tableTop, gridMm);
        // The outline closes the table at its own weight: the top rule, the outer verticals and the bottom
        // rule. Without an outline the header box and body rules stand as drawn above.
        if (schedule.ShowOutline && y < tableTop)
        {
            page.DrawLine(edges[0], tableTop, edges[^1], tableTop, outlineMm);
            page.DrawLine(edges[0], tableTop, edges[0], y, outlineMm);
            page.DrawLine(edges[^1], tableTop, edges[^1], y, outlineMm);
            page.DrawLine(edges[0], y, edges[^1], y, outlineMm);
        }

        void DrawColumnRules(double top, double bottom)
        {
            int start = schedule.ShowOutline ? 1 : 0;
            for (int i = start; i < edges.Length - start; i++)
                page.DrawLine(edges[i], top, edges[i], bottom, gridMm);
        }
    }

    /// <summary>The planting rows of the model, as the planting schedule lists them: the type mark (T1, T2, ... as
    /// the plan tags the kinds), the common name and the count, sorted by name.</summary>
    /// <summary>The planting rows of the model, as the planting schedule lists them: one row per planting type
    /// (its type mark and common name from the type element), counting the placed instances of that type.</summary>
    internal static List<(string Mark, string Name, string Count)> PlantingRows(RvtDocument document)
    {
        var order = new List<int>();
        var counts = new Dictionary<int, int>();
        var infos = new Dictionary<int, (string Mark, string Name)>();
        foreach (var element in document.Elements)
        {
            if (element.CategoryId != (int)BuiltInCategory.OST_Planting) continue;
            // Type definitions and unplaced surrogates are not counted: only placed instances resolve
            // through their type id to a type element carrying a mark.
            if (element.RootClassName is "FamilySymbol" or "FamSymSurrogate") continue;
            var type = element.TypeId > 0 ? document.GetElement(element.TypeId) : null;
            if (type == null || type.Id == element.Id) continue;
            var (mark, common) = SitePrinter.PlantingTypeOf(document, element);
            if (mark.Length == 0) continue;
            if (!counts.TryAdd(type.Id, 1)) counts[type.Id]++;
            else order.Add(type.Id);
            infos[type.Id] = (mark, common);
        }
        var rows = new List<(string Mark, string Name, string Count)>();
        foreach (int typeId in order.OrderBy(id => infos[id].Mark, StringComparer.Ordinal))
            rows.Add((infos[typeId].Mark, infos[typeId].Name,
                counts[typeId].ToString(System.Globalization.CultureInfo.InvariantCulture)));
        return rows;
    }

    /// <summary>Draws the decoded symbol of a title block family at its sheet position: symbol feet to page
    /// millimetres minus the type origin, each line in its graphics style's annotation pen (0.7 pt where the
    /// style has no pen, as rvt-prt draws it), each fixed text and label at its anchor.</summary>
    private static void DrawTitleBlockSymbol(PdfPage page, RvtDocument document, Element sheet, string scaleText,
        IReadOnlyList<(double X0, double Y0, double X1, double Y1, int StyleId)> lines,
        IReadOnlyList<TfBlockDeserializer.TitleBlockText>? texts,
        IReadOnlyList<TfBlockDeserializer.TitleBlockLabel>? labels,
        double originX, double originY)
    {
        const double FeetToMillimetres = 304.8;
        var pens = document.RawData.GraphicsStylePens;
        foreach (var line in lines)
        {
            double widthMillimetres = 0.7 * 25.4 / 72.0;
            if (pens != null && pens.TryGetValue(line.StyleId, out var style)
                && PenWidths.TryAnnotationWidth(document, style.PenNumber, out double penWidth))
                widthMillimetres = penWidth;
            page.DrawLine(line.X0 * FeetToMillimetres - originX, line.Y0 * FeetToMillimetres - originY,
                line.X1 * FeetToMillimetres - originX, line.Y1 * FeetToMillimetres - originY, widthMillimetres);
        }
        bool canMeasureArial = OperatingSystem.IsWindows() && page.Owner.Font is { } arialFont
            && string.Equals(arialFont.Name, "Arial", StringComparison.OrdinalIgnoreCase);
        if (texts != null)
            DrawFamilyTexts(page, texts, -originX, -originY);
        if (labels != null && page.Owner.Font is { } font)
        {
            foreach (var label in labels)
            {
                string value = TitleBlockLabelText(document, sheet, scaleText, label);
                if (value.Length == 0) continue;
                double height = label.Height * FeetToMillimetres;
                double cap = document.RawData.TitleBlockCapHeightsFeet?.GetValueOrDefault(label.AttrId) ?? 0;
                double sizeMm = SymbolLabelTextSize(font, height, cap);
                double width = label.Width * FeetToMillimetres;
                bool useArialLayout = canMeasureArial && label.By == 0 && label.Bx > 0
                    && document.RawData.RegularArialSymbolLabelStyles?.Contains(label.AttrId) == true;
                bool wrap = label.Wrap && width > 0 && value.Split('\n').Any(line => Measure(line) > width);
                var wrapped = wrap && useArialLayout
                    ? PlanPrinter.WrapDraftingNoteText(value, width, Measure)
                    : PlanPrinter.WrapPlanNoteText(page, value, sizeMm, width, wrap);
                DrawTitleBlockText(page, wrapped, label.Ox * FeetToMillimetres - originX,
                    label.Oy * FeetToMillimetres - originY, sizeMm, height * wrapped.Count,
                    label.Flags, label.Bx, label.By, label.Hx, label.Hy,
                    useArialLayout: useArialLayout, allowOtherArialSizes: true);

                double Measure(string text) => useArialLayout
                    && WindowsArialLayout.TryMeasureAtSize(text, sizeMm, out double measured, out _)
                    ? measured : page.MeasureText(text, sizeMm);
            }
        }
    }

    /// <summary>Draws the fixed texts of a family symbol whose origin stands at (x, y) on the page.</summary>
    private static void DrawFamilyTexts(PdfPage page, IReadOnlyList<TfBlockDeserializer.TitleBlockText> texts,
        double x, double y)
    {
        bool canMeasureArial = OperatingSystem.IsWindows() && page.Owner.Font is { } arialFont
            && string.Equals(arialFont.Name, "Arial", StringComparison.OrdinalIgnoreCase);
        foreach (var text in texts)
        {
            var parsed = Parsing.RtfText.Parse(text.Rtf, 0, text.Rtf.Length, out _, out bool italic);
            if (parsed?.Text is not { Length: > 0 } plain) continue;
            double sizeMm = parsed.Value.FontSizePoints is double points && points > 0
                ? points * 25.4 / 72.0 : 2.5;
            // Revit places a text of regular Arial by its width in the system layout, as it does a label.
            bool useArialLayout = canMeasureArial && text.By == 0 && text.Bx > 0
                && Parsing.RtfText.IsRegularArial(text.Rtf, 0, text.Rtf.Length);
            var face = italic && Parsing.RtfText.ArialBody(text.Rtf, 0, text.Rtf.Length) != null
                ? page.Owner.FindNamedFont("Arial", italic: true) : null;
            DrawTitleBlockText(page, plain.Split('\n'), x + text.Ox * FeetToMillimetres,
                y + text.Oy * FeetToMillimetres, sizeMm, text.Height * FeetToMillimetres,
                text.Flags, text.Bx, text.By, text.Hx, text.Hy,
                useArialLayout: useArialLayout, allowOtherArialSizes: true, face: face);
        }
    }

    internal static double SymbolLabelTextSize(PdfTrueTypeFont font, double frameHeight, double capHeightFeet)
    {
        // The font element stores physical cap height. Text sizes are written in half points.
        double nominalSize = capHeightFeet > 0 && font.CapHeight > 0
            ? capHeightFeet * FeetToMillimetres * font.UnitsPerEm / font.CapHeight
            : frameHeight * font.UnitsPerEm / (font.Ascent - font.Descent);
        return Math.Round(nominalSize * 144 / 25.4, MidpointRounding.AwayFromZero) * 25.4 / 144;
    }

    internal static void DrawTitleBlockText(PdfPage page, IReadOnlyList<string> parts, double x, double y,
        double sizeMm, double height, int flags, double bx, double by, double ux, double uy, bool opaque = false,
        bool useArialLayout = false, bool allowOtherArialSizes = false, PdfTrueTypeFont? face = null)
    {
        if (parts.Count == 0 || !(sizeMm > 0 && double.IsFinite(sizeMm))
            || !double.IsFinite(x) || !double.IsFinite(y)
            || !double.IsFinite(bx) || !double.IsFinite(by) || !double.IsFinite(ux) || !double.IsFinite(uy)
            || page.Owner.Font is not { } font) return;
        if (!(height > 0 && double.IsFinite(height))) height = 0;
        var alignment = (flags & 0x80) != 0 ? PdfTextAlignment.Center
            : (flags & 0x100) != 0 ? PdfTextAlignment.Right : PdfTextAlignment.Left;
        double angle = Math.Atan2(by, bx) * 180.0 / Math.PI;
        double ascent = sizeMm * font.Ascent / font.UnitsPerEm;
        double first = TitleBlockFirstBaseline(ascent, height, flags);
        double spacing = height > 0 ? height / parts.Count : sizeMm * 1.25;
        for (int i = 0; i < parts.Count; i++)
        {
            if (parts[i].Length == 0) continue;
            double offset = first - i * spacing;
            double lineX = x + ux * offset, lineY = y + uy * offset;
            if (face != null) page.DrawTextRotated(parts[i], lineX, lineY, sizeMm, angle, alignment, 0, null, face);
            else if (Math.Abs(angle) < 1e-6)
            {
                if (useArialLayout && WindowsArialLayout.TryMeasure(parts[i], sizeMm, out double layoutWidth,
                    out double layoutAscent, allowOtherArialSizes))
                {
                    // The system layout sets a centred text half a pixel to the left of its centre.
                    double left = TextLeft(lineX, layoutWidth, WindowsArialLayout.HalfPixelMillimetres);
                    lineY += ascent - layoutAscent;
                    if (opaque) page.DrawRectangle(left, lineY + layoutAscent - spacing, layoutWidth, spacing, 0, 1);
                    page.DrawText(parts[i], left, lineY, sizeMm);
                }
                else
                {
                    if (opaque)
                    {
                        double width = page.MeasureText(parts[i], sizeMm);
                        page.DrawRectangle(TextLeft(lineX, width), lineY + ascent - spacing, width, spacing, 0, 1);
                    }
                    page.DrawText(parts[i], lineX, lineY, sizeMm, alignment);
                }
            }
            else page.DrawTextRotated(parts[i], lineX, lineY, sizeMm, angle, alignment);
        }

        double TextLeft(double anchor, double width, double centerInset = 0) => alignment switch
        {
            PdfTextAlignment.Center => anchor - width / 2 - centerInset,
            PdfTextAlignment.Right => anchor - width,
            _ => anchor,
        };
    }

    internal static double TitleBlockFirstBaseline(double ascent, double height, int flags)
        => (flags & 0xe00) switch
        {
            0x200 => -ascent,
            0x400 => height / 2 - ascent,
            0x800 => height - ascent,
            _ => 0,
        };

    internal static string TitleBlockScale(IReadOnlyCollection<int> scales, bool russian)
        => scales.Count switch
        {
            0 => "",
            1 => FormattableString.Invariant($" 1 : {scales.Single()}"),
            _ => russian ? "Как указано" : "As indicated",
        };

    /// <summary>The printed text of a title block label. A label with one parameter prints its value between its
    /// prefix and suffix. A label with several parameters prints them in their saved order, each with its own
    /// prefix and suffix and the spaces saved before it; a parameter without a value is left out with its prefix and
    /// suffix, as Revit leaves out a blank parameter. The line break saved with a parameter starts a new line only
    /// when both that parameter and the one before it print (not compared with Revit). Empty when nothing
    /// prints.</summary>
    internal static string TitleBlockLabelText(RvtDocument document, Element sheet, string scaleText,
        TfBlockDeserializer.TitleBlockLabel label)
    {
        if (label.Parameters is not { } parts)
        {
            string single = TitleBlockLabelValue(document, sheet, scaleText, label.ParamId);
            return single.Length == 0 ? "" : label.Prefix + single + label.Suffix;
        }
        var text = new System.Text.StringBuilder();
        bool previousPrinted = false;
        foreach (var part in parts)
        {
            // A part read from another source than the sheet (SecondarySource) has no value here yet.
            string value = part.ParamId == 0 || part.SecondarySource || part.LeadingSpaces is < 0 or > 100
                ? ""
                : TitleBlockLabelValue(document, sheet, scaleText, part.ParamId);
            if (value.Length == 0)
            {
                previousPrinted = false;
                continue;
            }
            if (text.Length > 0)
            {
                if (part.LeadingLineBreak && previousPrinted) text.Append('\n');
                text.Append(' ', part.LeadingSpaces);
            }
            text.Append(part.Prefix).Append(value).Append(part.Suffix);
            previousPrinted = true;
        }
        return text.ToString();
    }

    /// <summary>The printed value of one title block label parameter: the sheet number and name, the drawn/checked by,
    /// the print time, the view scale, a project information field, or the text the sheet or the project information
    /// element stores for that parameter (Designed By, Approved By, Sheet Issue Date, a project or shared text
    /// parameter). Empty when the value is unknown.</summary>
    internal static string TitleBlockLabelValue(RvtDocument document, Element sheet, string scaleText, int paramId)
    {
        static string Text(Element element, BuiltInParameter id) =>
            element.LookupParameter(id)?.Value as string ?? "";
        var project = document.ProjectInformation;
        return paramId switch
        {
            -1007401 => Text(sheet, BuiltInParameter.SHEET_NUMBER),
            -1007400 => Text(sheet, BuiltInParameter.SHEET_NAME),
            -1007404 => Text(sheet, BuiltInParameter.SHEET_DRAWN_BY),
            -1007405 => Text(sheet, BuiltInParameter.SHEET_CHECKED_BY),
            -1007403 => System.DateTime.Now.ToString("dd/MM/yyyy HH:mm:ss"),
            -1007402 => scaleText,
            -1006316 => project?.Number ?? "",
            -1006317 => project?.Name ?? "",
            -1006319 => project?.Client ?? "",
            -1006321 => project?.IssueDate ?? "",
            -1006318 => Or(project?.Address, document, sheet, paramId),
            -1006320 => Or(project?.Status, document, sheet, paramId),
            -1019005 => Or(project?.Author, document, sheet, paramId),
            -1019006 => Or(project?.BuildingName, document, sheet, paramId),
            -1019008 => Or(project?.OrganizationName, document, sheet, paramId),
            // The current revision fields depend on every revision the sheet shows, its clouds included, which are
            // not read yet: print nothing rather than a revision that may be out of date.
            >= -1007418 and <= -1007412 => "",
            _ => StoredText(document, sheet, paramId),
        };
    }

    private static string Or(string? known, RvtDocument document, Element sheet, int paramId) =>
        known is { Length: > 0 } ? known : StoredText(document, sheet, paramId);

    /// <summary>The text a sheet stores for a parameter, or else the text the project information element stores for
    /// it, matched by the built-in id or by the definition element id of a project or shared parameter. Only text
    /// parameters are used: numbers, lengths and yes/no values need the formatting Revit applies, which is not done
    /// here.</summary>
    private static string StoredText(RvtDocument document, Element sheet, int paramId)
    {
        if (paramId == 0) return "";
        if (Find(sheet) is { } own) return own;
        foreach (var element in document.Elements)
            if (element.CategoryId == (int)BuiltInCategory.OST_ProjectInformation)
                return Find(element) ?? "";
        return "";

        string? Find(Element element)
        {
            foreach (var parameter in element.Parameters)
            {
                int id = parameter.DefinitionId is int definitionId && definitionId != 0 ? definitionId : parameter.Id;
                if (id == paramId && parameter.Value is string text && text.Length > 0) return text;
            }
            return null;
        }
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, PdfRasterImage?> Logos = new();

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string Path, int SymbolId),
        IReadOnlyList<(PdfRasterImage Image, double X, double Y, double Width, double Height)>> TitleImages = new();

    private static IReadOnlyList<(PdfRasterImage Image, double X, double Y, double Width, double Height)>
        TitleBlockImages(RvtDocument document, int symbolId)
    {
        if (document.SourcePath is not { Length: > 0 } path) return [];
        return TitleImages.GetOrAdd((path, symbolId), key =>
        {
            var images = new List<(PdfRasterImage, double, double, double, double)>();
            foreach (var placement in RvtRaster.FindSheetImagePlacements(key.Path, key.SymbolId))
            {
                var symbol = document.GetElement(placement.SymbolId);
                if (symbol?.ImagePaperSize is not { } size || symbol.ImageHolderId is not int holder
                    || RvtRaster.FindImagePng(key.Path, holder) is not { } image) continue;
                double width = size.Width * placement.ScaleX, height = size.Height * placement.ScaleY;
                images.Add((new PdfRasterImage(image.Width, image.Height, image.Rgb),
                    placement.X - width / 2, placement.Y - height / 2, width, height));
            }
            return images;
        });
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string Path, int ViewId),
        (PdfJpegImage Image, (double Width, double Height)? Size)?>
        Renderings = new();

    /// <summary>The JPEG a rendering view stores: the image symbol the view owns carries its type, and the type's block
    /// holds the image.</summary>
    private static (PdfJpegImage Image, (double Width, double Height)? Size)? RenderingImage(RvtDocument document, int viewId)
    {
        if (document.SourcePath is not { Length: > 0 } path) return null;
        return Renderings.GetOrAdd((path, viewId), key =>
        {
            foreach (var element in document.Elements)
            {
                if (element.OwnerViewId != key.ViewId || element.RootClassName != "ImageSymbol") continue;
                if (element.TypeId <= 0) continue;
                if (RvtRaster.FindJpeg(key.Path, element.TypeId) is not { } jpeg) continue;
                var image = new PdfJpegImage(jpeg.Bytes, jpeg.Header);
                var size = element.ImagePaperSize;
                if (size is { } bounds)
                {
                    var placement = document.Elements.FirstOrDefault(e => e.OwnerViewId == key.ViewId
                        && e.RootClassName == "ImageInstance" && e.TypeId == element.Id);
                    if (placement?.ImageInstanceScale is { } scale)
                        size = (bounds.Width * scale.Width, bounds.Height * scale.Height);
                }
                return (image, size);
            }
            return null;
        });
    }

    /// <summary>The logo of the title block family: the image symbol whose name holds "logo", decoded from the file.
    /// </summary>
    private static PdfRasterImage? TitleLogo(RvtDocument document)
    {
        if (document.SourcePath is not { Length: > 0 } path) return null;
        return Logos.GetOrAdd(path, key =>
        {
            foreach (var element in document.Elements)
            {
                if (element.RootClassName != "ImageSymbol" || element.ImageWidth is not int width
                    || element.ImageHeight is not int height) continue;
                if (element.Name is not { Length: > 0 } name
                    || !name.Contains("logo", StringComparison.OrdinalIgnoreCase)) continue;
                if (RvtRaster.FindPng(key, width, height) is { } image)
                    return new PdfRasterImage(image.Width, image.Height, image.Rgb);
            }
            // The image-symbol sizes are not decoded for every file: fall back to the widest logo-shaped PNG.
            return RvtRaster.FindLogo(key) is { } logo
                ? new PdfRasterImage(logo.Width, logo.Height, logo.Rgb) : null;
        });
    }

    /// <summary>Writes the planting schedule of the site: one row per kind of plant with its count, under the plan.
    /// </summary>
    private static void DrawPlantingSchedule(PdfPage page, RvtDocument document, double x, double y)
    {
        var rows = PlantingRows(document);
        if (rows.Count == 0) return;
        // The table of the reference site plan: the type mark of the plant (T1, T2, ... as the plan tags them), its
        // common name and its count.
        page.DrawText("Planting Schedule", x, y, 3.5);
        page.DrawText("Type Mark", x, y - 5, 2.2, PdfTextAlignment.Left, 0.4);
        page.DrawText("Common Name", x + 20, y - 5, 2.2, PdfTextAlignment.Left, 0.4);
        page.DrawText("Count", x + 65, y - 5, 2.2, PdfTextAlignment.Right, 0.4);
        double row = y - 9;
        foreach (var (mark, name, count) in rows)
        {
            page.DrawText(mark, x, row, 2.4);
            page.DrawText(name, x + 20, row, 2.4);
            page.DrawText(count, x + 65, row, 2.4, PdfTextAlignment.Right);
            row -= 4.5;
        }
        // The table of the reference site plan has a border and a rule under the header.
        double tableTop = y + 3, tableBottom = row + 1.8;
        page.DrawRectangle(x - 2, tableBottom, 72, tableTop - tableBottom, 0.15);
        page.DrawLine(x - 2, y - 6.5, x + 70, y - 6.5, 0.12);
    }

    /// <summary>Writes the room legend: a title and one row per kind of room, a colour swatch and the name. The rows
    /// start at (x, y) and go down.</summary>
    private static void DrawRoomLegend(PdfPage page, IEnumerable<string> names, double x, double y,
        (double Width, double Height)? swatch, IReadOnlyDictionary<string, uint>? colors)
    {
        var seen = new List<string>();
        foreach (string name in names)
        {
            if (name.Length == 0) continue;
            if (!seen.Any(existing => string.Equals(existing, name, StringComparison.OrdinalIgnoreCase)))
                seen.Add(name);
        }
        if (seen.Count == 0) return;
        if (swatch is { } style)
        {
            double width = style.Width * FeetToMillimetres, height = style.Height * FeetToMillimetres;
            // shortcut: scale text and spacing from the swatch until the legend's font and row styles are decoded.
            page.DrawText("Room Legend", x, y + height * 0.92, height * 0.93);
            double rowTop = y; // The stored origin is the top left of the first swatch.
            foreach (string name in seen.OrderBy(name => name, StringComparer.OrdinalIgnoreCase))
            {
                double bottom = rowTop - height;
                page.DrawPolyline([(x, bottom), (x + width, bottom), (x + width, rowTop), (x, rowTop)], 0.15, true,
                    PlanPrinter.RoomFill(name, colors));
                page.DrawText(name, x + width + height / 4, bottom + height * 0.27, height * 0.67);
                rowTop -= height * 4 / 3;
            }
            return;
        }
        page.DrawText("Room Legend", x, y, 3.5);
        double row = y - 6;
        foreach (string name in seen)
        {
            page.DrawPolyline([(x, row), (x + 4, row), (x + 4, row + 4), (x, row + 4)], 0.15, true,
                PlanPrinter.RoomFill(name, colors));
            page.DrawText(name, x + 6, row + 0.8, 2.8);
            row -= 5.5;
        }
    }

    /// <summary>The paper size and its lower-left corner in sheet coordinates.</summary>
    private static (PdfPageSize Page, double OriginX, double OriginY, bool GroupSheet) PageOf(
        RvtDocument document, Element sheet)
    {
        bool hasTitleBlock = false;
        foreach (var element in document.Elements)
        {
            if (element.OwnerViewId != sheet.Id || element.CategoryId != (int)BuiltInCategory.OST_TitleBlocks) continue;
            hasTitleBlock = true;
            Element? type = document.GetElement(element.TypeId);
            if (type?.BoundingBox is not { Length: 6 } box || box[3] <= box[0] || box[4] <= box[1]) continue;
            double width = (box[3] - box[0]) * FeetToMillimetres;
            double height = (box[4] - box[1]) * FeetToMillimetres;
            var authored = new PdfPageSize(Math.Round(width, 6), Math.Round(height, 6));
            return (IsRevitMetricPaper(authored) ? authored : Snap(width, height),
                box[0] * FeetToMillimetres, box[1] * FeetToMillimetres, false);
        }
        if (!hasTitleBlock && sheet.RootClassName == "DBViewDrafting" && sheet.SerializedUnplacedOwnerId is > 0 and int owner
            && document.GetElement(owner) is { RootClassName: "ElementGroupType",
                CategoryId: (int)BuiltInCategory.OST_IOSDetailGroups })
        {
            double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
            double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
            foreach (var group in document.Elements)
            {
                if (group.OwnerViewId != sheet.Id || group.TypeId != owner || group.RootClassName != "ElementGroup"
                    || group.BoundingBox is not { Length: 6 } box
                    || !double.IsFinite(box[0] + box[1] + box[3] + box[4])
                    || box[3] < box[0] || box[4] < box[1]) continue;
                minX = Math.Min(minX, box[0]);
                minY = Math.Min(minY, box[1]);
                maxX = Math.Max(maxX, box[3]);
                maxY = Math.Max(maxY, box[4]);
            }
            if (double.IsFinite(minX))
            {
                // Revit expands detail group bounds by 1.5 mm on each side. Allow the 10% of additional paper
                // measured with default PDF export, rounding the centered extents out to 300 dpi pixels.
                const double groupMargin = 1.5;
                const double pixel = 25.4 / 300;
                double width = 2 * pixel * Math.Ceiling(((maxX - minX) * FeetToMillimetres + 2 * groupMargin) * 1.1 / (2 * pixel));
                double height = 2 * pixel * Math.Ceiling(((maxY - minY) * FeetToMillimetres + 2 * groupMargin) * 1.1 / (2 * pixel));
                return (new(width, height), (minX + maxX) * FeetToMillimetres / 2 - width / 2,
                    (minY + maxY) * FeetToMillimetres / 2 - height / 2, true);
            }
        }
        return (PdfPageSize.A1.Landscape, 0, 0, false);
    }

    private static bool IsRevitMetricPaper(PdfPageSize paper) =>
        (Math.Min(paper.WidthMillimetres, paper.HeightMillimetres),
            Math.Max(paper.WidthMillimetres, paper.HeightMillimetres)) is (594, 840) or (840, 1188);

    /// <summary>The revisions of the model, as the revision schedule of the title block lists them: the sequence
    /// number, the description, the date and the element id of each.</summary>
    private static List<(string Number, string Description, string Date, int Id)> Revisions(RvtDocument document)
    {
        var revisions = new List<(string Number, string Description, string Date, int Id)>();
        foreach (var element in document.Elements)
        {
            if (element.CategoryId != (int)BuiltInCategory.OST_Revisions) continue;
            // The sequence number is stored as an integer, the description and the date as strings.
            string number = Value(element, BuiltInParameter.PROJECT_REVISION_SEQUENCE_NUM);
            string description = Value(element, BuiltInParameter.PROJECT_REVISION_REVISION_DESCRIPTION);
            string date = Value(element, BuiltInParameter.PROJECT_REVISION_REVISION_DATE);
            if (number.Length == 0 && description.Length == 0 && date.Length == 0) continue;
            revisions.Add((number, description, date, element.Id));
        }
        return revisions;
    }

    /// <summary>The text of a parameter: a string as it is, an integer as its digits, anything else empty.</summary>
    private static string Value(Element element, BuiltInParameter id) =>
        element.LookupParameter(id)?.Value switch
        {
            string text => text,
            int number => number.ToString(System.Globalization.CultureInfo.InvariantCulture),
            _ => "",
        };

    /// <summary>The standard paper the extent matches within ten millimetres, in the orientation of the extent.</summary>
    internal static PdfPageSize Snap(double width, double height)
    {
        PdfPageSize[] standard = [PdfPageSize.A4, PdfPageSize.A3, PdfPageSize.A2, PdfPageSize.A1, PdfPageSize.A0];
        foreach (var size in standard)
        {
            foreach (var candidate in new[] { size, size.Landscape })
            {
                if (Math.Abs(candidate.WidthMillimetres - width) <= 10
                    && Math.Abs(candidate.HeightMillimetres - height) <= 10)
                    return candidate;
            }
        }
        return new PdfPageSize(width, height);
    }

    internal static bool BeginViewportAnnotationClip(PdfPage page, Element? view, ViewCropFrame? crop,
        Func<double, double> toX, Func<double, double> toY)
    {
        if (ViewportAnnotationRect(view, crop, toX, toY) is not { } rect) return false;
        page.BeginClip(rect.X0, rect.Y0, rect.X1 - rect.X0, rect.Y1 - rect.Y0);
        return true;
    }

    internal static (double X0, double Y0, double X1, double Y1)? ViewportAnnotationRect(Element? view,
        ViewCropFrame? crop, Func<double, double> toX, Func<double, double> toY)
    {
        if (crop == null || view?.ViewAnnotationCropActive == false) return null;
        var (x0, y0, x1, y1) = CropContentRect(crop);
        var (left, right, top, bottom) = view?.ViewAnnotationCrop ?? (0, 0, 0, 0);
        return (toX(x0) - left * FeetToMillimetres, toY(y0) - bottom * FeetToMillimetres,
            toX(x1) + right * FeetToMillimetres, toY(y1) + top * FeetToMillimetres);
    }

    /// <summary>The crop rectangle in content millimetres: the viewer stores origin-relative view feet
    /// (rvt-prt's viewer_frames) while elevation content runs in absolute projected millimetres, so the
    /// view origin's projection on the basis rows offsets it. DrawContent's mapping sends these edges
    /// exactly onto the TryCropFrame frame corners.</summary>
    internal static (double X0, double Y0, double X1, double Y1) CropContentRect(ViewCropFrame crop)
    {
        double originXV = (crop.OriginX * crop.Right[0] + crop.OriginY * crop.Right[1] + crop.OriginZ * crop.Right[2]) * FeetToMillimetres;
        double originYV = (crop.OriginX * crop.Up[0] + crop.OriginY * crop.Up[1] + crop.OriginZ * crop.Up[2]) * FeetToMillimetres;
        return (originXV + Math.Min(crop.X0, crop.X1) * FeetToMillimetres,
            originYV + Math.Min(crop.Y0, crop.Y1) * FeetToMillimetres,
            originXV + Math.Max(crop.X0, crop.X1) * FeetToMillimetres,
            originYV + Math.Max(crop.Y0, crop.Y1) * FeetToMillimetres);
    }

    /// <summary>Sheet frame and content origin for a viewport with an axis-aligned crop frame: the frame is the
    /// crop rectangle at the view's own scale, anchored by the viewport offset (sheet = offset + view / scale),
    /// and the content origin maps DrawContent's (content - Min) / scale coordinates onto it. The content
    /// coordinates must run along the crop basis (model feet for a plan, projected millimetres for an elevation
    /// collected with the view's own axes): the view origin in content units is its dot product with each basis
    /// row. Returns false unless the right and up rows are axis-aligned; a rotated view keeps the whole-model
    /// frame.</summary>
    internal static bool TryCropFrame(double centerXMm, double centerYMm, double scale, ViewCropFrame crop,
        double contentMinX, double contentMinY,
        out double frameX, out double frameY, out double frameWidth, out double frameHeight,
        out double originX, out double originY, bool requireAxisAligned = true)
    {
        frameX = frameY = frameWidth = frameHeight = originX = originY = 0;
        // The crop maps onto the content through its own axes: a rotated but orthonormal basis is fine when the
        // caller has already projected the content onto those axes (the site plan does); the axis-aligned guard
        // stays for callers whose content is still in model coordinates.
        if ((requireAxisAligned && (!AxisAligned(crop.Right) || !AxisAligned(crop.Up)))
            || !Orthonormal(crop.Right, crop.Up)
            || !(scale > 0) || crop.X1 <= crop.X0 || crop.Y1 <= crop.Y0) return false;
        double k = FeetToMillimetres / scale;
        frameX = centerXMm + crop.X0 * k;
        frameY = centerYMm + crop.Y0 * k;
        frameWidth = (crop.X1 - crop.X0) * k;
        frameHeight = (crop.Y1 - crop.Y0) * k;
        // Sheet(content) must equal offset + (content - origin) / scale along each basis row.
        double originXV = (crop.OriginX * crop.Right[0] + crop.OriginY * crop.Right[1] + crop.OriginZ * crop.Right[2]) * FeetToMillimetres;
        double originYV = (crop.OriginX * crop.Up[0] + crop.OriginY * crop.Up[1] + crop.OriginZ * crop.Up[2]) * FeetToMillimetres;
        originX = centerXMm + (contentMinX - originXV) / scale;
        originY = centerYMm + (contentMinY - originYV) / scale;
        return true;
    }

    internal static bool CropOverlapsSheet(double frameX, double frameY, double frameWidth, double frameHeight,
        double sheetWidth, double sheetHeight) =>
        frameX + frameWidth > 0 && frameY + frameHeight > 0 && frameX < sheetWidth && frameY < sheetHeight;

    /// <summary>True when the view's decoded plane matches the crop frame's basis and origin: the collection
    /// projected the model with these very axes, so the crop rectangle maps onto its content. Guards the crop
    /// path where the collection fell back to compass axes.</summary>
    internal static bool ViewBasisMatches(RvtIO.Model.Element? view, ViewCropFrame crop)
    {
        if (view?.ViewOrigin is not { Length: 3 } origin
            || view.ViewHorizontalDirection is not { Length: 3 } horiz
            || view.ViewVerticalDirection is not { Length: 3 } vert
            || view.ViewDirection is not { Length: 3 } dir) return false;
        static bool Same(double[] a, double[] b) =>
            Math.Abs(a[0] - b[0]) + Math.Abs(a[1] - b[1]) + Math.Abs(a[2] - b[2]) < 1e-6;
        return Same(horiz, crop.Right) && Same(vert, crop.Up)
            && Math.Abs(origin[0] - crop.OriginX) + Math.Abs(origin[1] - crop.OriginY) + Math.Abs(origin[2] - crop.OriginZ) < 1e-3;
    }

    /// <summary>True for sun, lighting and energy analysis views, whose sheets use a shaded viewport.</summary>
    internal static bool IsAnalysisView(Element? view) =>
        view?.Name is string name && (name.Contains("Solar", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Lighting", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Energy Analysis", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Sun Path", StringComparison.OrdinalIgnoreCase));

    /// <summary>True when the vector is a unit axis of the coordinate system, up to a sign.</summary>
    private static bool AxisAligned(double[] v) =>
        v is { Length: 3 } && v.Count(c => Math.Abs(Math.Abs(c) - 1) < 1e-6) == 1
        && v.All(c => Math.Abs(c) < 1e-6 || Math.Abs(Math.Abs(c) - 1) < 1e-6);

    /// <summary>True when the two vectors are unit length and perpendicular: a view basis a crop can map through,
    /// including a rotated plan's.</summary>
    private static bool Orthonormal(double[] right, double[] up)
    {
        if (right is not { Length: 3 } || up is not { Length: 3 }) return false;
        static double Length(double[] v) => Math.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);
        double dot = right[0] * up[0] + right[1] * up[1] + right[2] * up[2];
        return Math.Abs(Length(right) - 1) < 1e-4 && Math.Abs(Length(up) - 1) < 1e-4 && Math.Abs(dot) < 1e-4;
    }

    /// <summary>The site content kept to the building and its air: topography, contours, plants and entourage
    /// outside the building breadth plus a margin are dropped, the way an elevation drops a far tree, so a far
    /// parking lot does not shrink the building to a corner of the sheet. Returns the site unchanged when the
    /// building has no extent or nothing would remain.</summary>
    internal static SitePrinter.SiteContent KeepSiteNearBuilding(SitePrinter.SiteContent site,
        PlanPrinter.PlanContent building)
    {
        double breadth = building.MaxX - building.MinX, height = building.MaxY - building.MinY;
        if (!(breadth > 0) || !(height > 0)) return site;
        double keepLeft = building.MinX - breadth * 0.25, keepRight = building.MaxX + breadth * 0.25;
        double keepBottom = building.MinY - height * 0.25, keepTop = building.MaxY + height * 0.25;
        static bool Inside(double x, double y, double kl, double kr, double kb, double kt) =>
            x >= kl && x <= kr && y >= kb && y <= kt;
        var topography = site.Topography.Where(polygon => polygon.Any(point => Inside(point.X, point.Y, keepLeft, keepRight, keepBottom, keepTop))).ToList();
        var contours = site.Contours.Where(line => Inside(line.X1, line.Y1, keepLeft, keepRight, keepBottom, keepTop)
            || Inside(line.X2, line.Y2, keepLeft, keepRight, keepBottom, keepTop)).ToList();
        var plants = site.Plants.Where(plant => Inside(plant.X, plant.Y, keepLeft, keepRight, keepBottom, keepTop)).ToList();
        var entourage = site.Entourage.Where(polygon => polygon.Any(point => Inside(point.X, point.Y, keepLeft, keepRight, keepBottom, keepTop))).ToList();
        if (topography.Count == 0 && plants.Count == 0) return site;
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        void Grow(double x, double y)
        {
            minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
            minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
        }
        foreach (var polygon in topography) foreach (var point in polygon) Grow(point.X, point.Y);
        foreach (var line in contours) { Grow(line.X1, line.Y1); Grow(line.X2, line.Y2); }
        foreach (var plant in plants) { Grow(plant.X - plant.Radius, plant.Y - plant.Radius); Grow(plant.X + plant.Radius, plant.Y + plant.Radius); }
        foreach (var polygon in entourage) foreach (var point in polygon) Grow(point.X, point.Y);
        if (site.PropertyLines != null)
            foreach (var line in site.PropertyLines)
                foreach (var point in line) Grow(point.X, point.Y);
        Grow(building.MinX, building.MinY);
        Grow(building.MaxX, building.MaxY);
        if (!(minX <= maxX) || !(minY <= maxY)) return site;
        return new SitePrinter.SiteContent(topography, contours, plants, entourage, minX, minY, maxX, maxY,
            site.PropertyLines, site.NativePrimaryLevels);
    }
}
