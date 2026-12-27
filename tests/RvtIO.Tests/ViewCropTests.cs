using System.Buffers.Binary;
using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Print;
using Xunit;

namespace RvtIO.Tests;

/// <summary>Viewport crop boxes (BlockParser.CollectViewCrops), their join to views
/// (ElementBuilder.ApplyViewCrops) and the sheet frame math (SheetComposer.TryCropFrame):
/// the crop rectangle a viewport draws at the view's own scale (rvt-prt's to_sheet). Also the
/// viewport title extension lines (m_labelOrigin, m_labelLength per viewport).</summary>
public class ViewCropTests
{
    private static byte[] ChunkWithViewerBlock(uint eid, double[] origin, double[][] basis,
        double[] offsets, byte[] flags, int viewId = 312)
    {
        var payload = new List<byte>();
        payload.AddRange(new byte[64]);
        foreach (double v in origin) payload.AddRange(BitConverter.GetBytes(v));
        foreach (var row in basis) foreach (double v in row) payload.AddRange(BitConverter.GetBytes(v));
        foreach (double v in offsets) payload.AddRange(BitConverter.GetBytes(v));
        payload.AddRange(flags);
        // The viewed element id 62 bytes past the end of the bounded space.
        payload.AddRange(new byte[62]);
        payload.AddRange(BitConverter.GetBytes(viewId));
        payload.AddRange(new byte[64]);
        var chunk = new byte[16 + payload.Count];
        BinaryPrimitives.WriteUInt32LittleEndian(chunk, eid);
        BinaryPrimitives.WriteInt32LittleEndian(chunk.AsSpan(8), payload.Count);
        BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(12), 0x000005BF);
        payload.ToArray().CopyTo(chunk, 16);
        return chunk;
    }

    private static readonly double[] Origin = [0, 0, 0];
    private static readonly double[][] Basis = [[1, 0, 0], [0, 1, 0], [0, 0, -1]];
    private static readonly double[] Offsets = [74.2701626513909, -39.85500265497097, 22.32640997306359, -63.25313010110109, 100, -100];
    private static readonly byte[] Flags = [1, 1, 1, 1, 0, 0, 1];

    [Fact]
    public void CollectViewCrops_ReadsCropBoxOfViewerBlock()
    {
        var state = new ParsingState();

        BlockParser.CollectViewCrops(ChunkWithViewerBlock(313, Origin, Basis, Offsets, Flags), state);

        var crop = Assert.Contains(313u, state.ViewCropBlocks);
        Assert.Equal([0, 0, 0], crop.Origin);
        Assert.Equal(74.2701626513909, crop.Offsets[0], 9);
        Assert.Equal([true, true, true, true, false, false], crop.BoundActive);
    }

    [Fact]
    public void CollectViewCrops_FindsPatternInAnyBlockClass()
    {
        var chunk = ChunkWithViewerBlock(313, Origin, Basis, Offsets, Flags);
        // Not the viewer class: the pattern, not the file-specific class index, identifies the box.
        BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(12), 0x00000001);
        var state = new ParsingState();

        BlockParser.CollectViewCrops(chunk, state);

        Assert.Contains(313u, state.ViewCropBlocks);
    }

    [Fact]
    public void CollectViewCrops_RejectsGarbage()
    {
        var chunk = new byte[16 + 160];
        BinaryPrimitives.WriteUInt32LittleEndian(chunk, 313);
        BinaryPrimitives.WriteInt32LittleEndian(chunk.AsSpan(8), 160);
        BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(12), 0x000005BF);
        for (int i = 0; i < 160; i++) chunk[16 + i] = (byte)(i * 7);
        var state = new ParsingState();

        BlockParser.CollectViewCrops(chunk, state);

        Assert.Empty(state.ViewCropBlocks);
    }

    [Fact]
    public void CollectViewCrops_AcrossChunksKeepsTheFirstBoxOfAnIdInChunkOrder()
    {
        var chunks = new List<byte[]>
        {
            ChunkWithViewerBlock(313, Origin, Basis, Offsets, Flags),
            ChunkWithViewerBlock(500, Origin, Basis, Offsets, Flags),
            ChunkWithViewerBlock(313, Origin, Basis, Offsets, Flags, viewId: 999),
        };
        var state = new ParsingState();

        BlockParser.CollectViewCrops(chunks, state);

        Assert.Equal([313u, 500u], state.ViewCropBlocks.Keys);
        Assert.Equal(312, state.ViewCropBlocks[313].RawViewId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ParseBlocks_ReadsTheCropBoxWhetherThePartitionsAreInMemoryOrInScratch(bool scratch)
    {
        var chunks = new PartitionChunks(scratch ? new PartitionChunks.Backing(new MemoryStream()) : null);
        chunks.Add(ChunkWithViewerBlock(313, Origin, Basis, Offsets, Flags));
        var state = new ParsingState { Chunks = chunks };

        RvtFileReader.ParseBlocks(state, null);

        Assert.Contains(313u, state.ViewCropBlocks);
    }

    private static (ParsingState State, Element View) JoinedState(int viewId = 312)
    {
        var state = new ParsingState();
        state.ViewCropBlocks[313] = ([0, 0, 10], [[1, 0, 0], [0, 1, 0], [0, 0, -1]],
            [45.0, -20.0, 15.0, -50.0, 100, -100], [true, true, true, true, false, false], viewId);
        var view = new Element { Id = 312 };
        return (state, view);
    }

    [Fact]
    public void ApplyViewCrops_JoinsViewerBoxToItsView()
    {
        var (state, view) = JoinedState();
        var info = new RevitFileInfo { Elements = [view] };

        ElementBuilder.ApplyViewCrops(info, state);

        Assert.NotNull(view.ViewCrop);
        Assert.Equal(-20.0, view.ViewCrop!.X0, 9);
        Assert.Equal(-50.0, view.ViewCrop.Y0, 9);
        Assert.Equal(45.0, view.ViewCrop.X1, 9);
        Assert.Equal(15.0, view.ViewCrop.Y1, 9);
        Assert.True(view.ViewCrop.Active);
        Assert.Equal([1, 0, 0], view.ViewCrop.Right);
        Assert.Equal([0, 1, 0], view.ViewCrop.Up);
    }

    [Theory]
    [InlineData(-37.5, -37.5)]
    [InlineData(0.0, null)]
    [InlineData(-0.0, null)]
    [InlineData(23.4, null)]
    public void ApplyViewCrops_KeepsANearBoundSavedInFrontOfTheOrigin(double near, double? expected)
    {
        var state = new ParsingState();
        state.ViewCropBlocks[313] = ([0, 0, 10], [[1, 0, 0], [0, 1, 0], [0, 0, -1]],
            [45.0, -20.0, 15.0, -50.0, 100, near], [true, true, true, true, true, false], 312);
        var view = new Element { Id = 312 };

        ElementBuilder.ApplyViewCrops(new RevitFileInfo { Elements = [view] }, state);

        Assert.Equal(expected, view.ViewCrop!.NearClip);
    }

    [Theory]
    [InlineData(310, true)]
    [InlineData(311, false)]
    public void ApplyViewCrops_KeepsAReferenceBoundaryOnItsOwningMarker(int owner, bool attached)
    {
        var (state, view) = JoinedState();
        var parent = new Element { Id = 310 };
        var marker = new Element { Id = 55, SerializedOwnerDbViewId = owner };
        var boundary = new ViewCropFrame(0, 0, 10, [1, 0, 0], [0, 1, 0], [0, 0, -1], 10, 20, 30, 40, true);
        state.ViewCropBlocks[55] = state.ViewCropBlocks[313];
        state.ViewCropBlocks.Remove(313);
        state.SectionViews[55] = (1, new(310, 0, null, CalloutHead: [35, 40, 0],
            ReferencedViewId: view.Id, ReferenceBoundary: boundary));

        ElementBuilder.ApplyViewCrops(new RevitFileInfo { Elements = [view, parent, marker] }, state);

        Assert.Null(view.ViewCrop);
        Assert.Equal(attached ? boundary : null, marker.ReferenceCallout?.Boundary);
    }

    [Fact]
    public void ApplyViewCrops_InactiveBoundsKeepWholeModel()
    {
        // No active side (a crop region switched off): the rectangle spans ±10000 and counts as off.
        var state = new ParsingState();
        state.ViewCropBlocks[313] = ([0, 0, 0], [[1, 0, 0], [0, 1, 0], [0, 0, -1]],
            [10000.0, -10000.0, 10000.0, -10000.0, 100, -100], [false, false, false, false, false, false], 312);
        var view = new Element { Id = 312 };
        var info = new RevitFileInfo { Elements = [view] };

        ElementBuilder.ApplyViewCrops(info, state);

        Assert.NotNull(view.ViewCrop);
        Assert.False(view.ViewCrop!.Active);
    }

    [Theory]
    [InlineData(1, false, true)]
    [InlineData(2, false, false)]
    [InlineData(1, null, false)]
    public void ApplyViewCrops_RequiresAConfirmedOrthographicProjectionAndSectionBoxState(
        int projection, bool? boxEnabled, bool expected)
    {
        var (state, view) = JoinedState();
        view.NativeRootClassName = "DBView3d";
        var viewer = new TfBlockDeserializer.NativeParams();
        viewer.Fields["621:m_projMethodType"] = projection;
        viewer.Fields["4122:m_modelClipBoxId"] = 314;
        state.NativeParams[313] = viewer;
        var box = new TfBlockDeserializer.NativeParams { ModelClipBoxEnabled = boxEnabled };
        box.Fields["2505:m_viewer3dId"] = 313;
        state.NativeParams[314] = box;
        var display = new ViewModelDisplay(7, true, true, 0);
        state.ThreeDimensionalDisplay[312] = display;

        ElementBuilder.ApplyViewCrops(new RevitFileInfo { Elements = [view] }, state);

        Assert.Equal(expected, view.HasSavedOrthographicProjection);
        Assert.Null(view.OrthographicModelBounds);
        if (expected) Assert.Same(display, view.OrthographicDisplay);
    }

    [Theory]
    [InlineData(312, 3, 1, true)]
    [InlineData(999, 3, 1, false)]
    [InlineData(312, 2, 1, false)]
    [InlineData(312, 3, 0, false)]
    [InlineData(312, 3, null, false)]
    public void ApplyViewCrops_ReadsTheSunOfALightingSettingThatFollowsTheCamera(
        int ownerView, int type, int? relativeToView, bool followed)
    {
        var (state, view) = JoinedState();
        view.NativeRootClassName = "DBView3d";
        var viewer = new TfBlockDeserializer.NativeParams();
        viewer.Fields["621:m_projMethodType"] = 1;
        viewer.Fields["4122:m_modelClipBoxId"] = 314;
        state.NativeParams[313] = viewer;
        var box = new TfBlockDeserializer.NativeParams { ModelClipBoxEnabled = false };
        box.Fields["2505:m_viewer3dId"] = 313;
        state.NativeParams[314] = box;
        var sun = new TfBlockDeserializer.NativeParams();
        sun.Fields["m_ownerDBViewId"] = ownerView;
        sun.Fields["3878:m_type"] = type;
        if (relativeToView is int relative) sun.Fields["3878:m_bRelativeToView"] = relative;
        sun.DoubleFields["3878:m_dAzimuth"] = 0.5;
        sun.DoubleFields["3878:m_dAltitude"] = 0.75;
        state.NativeParams[700] = sun;
        var display = new ViewModelDisplay(4, false, false, 0) { Lighting = new(1, 0, 100, 40, 700, 1, 0) };
        state.ThreeDimensionalDisplay[312] = display;

        ElementBuilder.ApplyViewCrops(new RevitFileInfo { Elements = [view] }, state);

        var saved = view.OrthographicDisplay!;
        Assert.Equal(display.Lighting with { ViewRelativeSun = null }, saved.Lighting! with { ViewRelativeSun = null });
        (double, double)? expected = followed ? (0.5, 0.75) : null;
        Assert.Equal(expected, saved.Lighting!.ViewRelativeSun);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, null)]   // the order of a Revit 2022 file stays
    public void ApplyViewCrops_TakesTheViewerTheFileHasBeforeAFalseBlockOfTheScan(bool ownSchema, bool? annotationCrop)
    {
        var state = new ParsingState();
        if (ownSchema)
        {
            state.WideSchema = new FileSchema(new SchemaDocument());
            state.R22View = true;
        }
        state.ViewCropBlocks[0x320020] = (Origin, Basis, Offsets, [true, true, true, true, false, false], 312);
        state.FramedViewCrops[313] = (Origin, Basis, Offsets, [true, true, true, true, false, false], 312);
        state.NativeParams[313] = new TfBlockDeserializer.NativeParams();
        state.NativeParams[313].Fields["621:m_bAnnotationCropActive"] = 0;
        var view = new Element { Id = 312, NativeRootClassName = "DBViewPlan" };

        ElementBuilder.ApplyViewCrops(new RevitFileInfo { Elements = [view, new Element { Id = 313 }] }, state);

        Assert.True(view.ViewCrop!.Active);
        Assert.Equal(annotationCrop, view.ViewAnnotationCropActive);
    }

    [Theory]
    // The stored mode: 1 clips with a line and 2 without; 0 and -1 leave it to the far side of the box.
    [InlineData("DBViewSection", -1, true, true, false)]
    [InlineData("DBViewSection", -1, false, false, false)]
    [InlineData("DBViewSection", 0, true, true, false)]
    [InlineData("DBViewSection", 0, false, false, false)]
    [InlineData("DBViewSection", 1, true, true, true)]
    [InlineData("DBViewSection", 2, true, true, false)]
    [InlineData("DBViewSection", null, true, false, false)]
    [InlineData("DBViewPlan", 2, true, false, false)]
    public void ApplyViewCrops_ReadsTheFarClippingOfASection(string viewClass, int? stored, bool farSideActive,
        bool clips, bool line)
    {
        var state = new ParsingState();
        state.ViewCropBlocks[313] = ([0, 0, 10], [[1, 0, 0], [0, 1, 0], [0, 0, -1]],
            [45.0, -20.0, 15.0, -50.0, 37.5, -100], [true, true, true, true, farSideActive, false], 312);
        var view = new Element { Id = 312, NativeRootClassName = viewClass };
        if (stored is int mode)
        {
            state.NativeParams[312] = new TfBlockDeserializer.NativeParams();
            state.NativeParams[312].Fields["108:m_backClipping"] = mode;
        }

        ElementBuilder.ApplyViewCrops(new RevitFileInfo { Elements = [view] }, state);

        Assert.Equal(clips ? 37.5 : null, view.ViewCrop!.FarClip);
        Assert.Equal(line, view.ViewCrop.FarClipLine);
    }

    [Fact]
    public void FarClippingMode_IsKeptByAProductionParse() =>
        Assert.True(TfBlockDeserializer.IsCapturedInProduction("108:m_backClipping"));

    [Fact]
    public void ApplyViewCrops_UnknownViewIsIgnored()
    {
        // The stored viewed id names no view: no frame is attached anywhere.
        var (state, _) = JoinedState(viewId: 999999);
        var view = new Element { Id = 312 };
        var info = new RevitFileInfo { Elements = [view] };

        ElementBuilder.ApplyViewCrops(info, state);

        Assert.Null(view.ViewCrop);
    }

    [Theory]
    [InlineData(true, 0.125, true, 312, true, true)]
    [InlineData(false, 0.125, false, 312, true, true)]
    [InlineData(true, -0.125, false, 105, true, true)]
    [InlineData(true, 0.125, true, 312, false, true)]
    [InlineData(true, 0.125, true, 312, false, false)]
    [InlineData(true, 0.125, true, 312, false, true, true, true)]
    [InlineData(true, 0.125, true, 312, false, true, true, false)]
    // A viewer that names the view it was drawn in stores that view's data after the annotation offsets and the
    // view layout, whether the annotation crop is on or off.
    [InlineData(true, 0.125, true, 312, true, true, false, true, 777)]
    [InlineData(false, 0.125, false, 312, true, true, false, true, 777)]
    // A file of a later release stores the label of the reference after the callouts.
    [InlineData(true, 0.125, true, 312, true, true, false, true, 777, "Sim")]
    [InlineData(false, 0.125, false, 312, true, true, false, true, 777, "")]
    public void SectionViewer_ReadsAnnotationOffsetsAndParentCallout(
        bool active, double left, bool hasCrop, int calloutView, bool straight, bool matchingAnchor,
        bool reference = false, bool boundaryActive = true, int drawnIn = 0, string? referenceLabel = null)
    {
        const uint sectionId = 55;
        const ushort sectionClass = 3545, annotationOffsetsClass = 334;
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(sectionId);
        writer.Write(0u);
        writer.Write(0u);
        writer.Write(sectionClass);
        writer.Write(new byte[9 * 4]); // Element stores and pointers, all null or empty.
        writer.Write(sectionId);
        writer.Write(new byte[7 * 4 + 3]); // Other Element IDs and flags.
        foreach (double value in new double[]
        {
            1, 2, 3,                        // Origin.
            0, 1, 0, 0, 0, 1, 1, 0, 0,      // Right, up, view direction.
            6, 4, 9, 5, 0, 0,               // Upper and lower bounds by axis.
        }) writer.Write(value);
        writer.Write(new byte[] { 1, 1, 1, 1, 0, 0 });
        writer.Write(boundaryActive);
        writer.Write(uint.MaxValue);
        writer.Write(annotationOffsetsClass);
        writer.Write(new byte[7 * 8]); // Viewer placement.
        writer.Write(345); // Viewed DBView ID.
        writer.Write(new byte[3 * 4 + 2 + 2]); // Other IDs, method and flags preceding the reference flag.
        writer.Write(reference);
        writer.Write(active);
        WritePointer(4114); // ViewLayout.
        writer.Write(0u); // Crop loops.
        writer.Write(0.01);
        writer.Write(new byte[6 * 8]); // Section offsets.
        writer.Write(312); // Parent view.
        writer.Write(new byte[3 * 4 + 4]); // Old parent, creation method, angle and flags.
        writer.Write(0u); // Empty front cut.
        WritePointer(885); // Creation view data.
        writer.Write(1); // One CalloutGraphicsViewData.
        writer.Write(calloutView);
        writer.Write(1.25);
        writer.Write(2.5);
        writer.Write(3.75);
        writer.Write(new byte[48]); // Eye offset and leader end.
        foreach (double value in new[] { 1.25, 2d, 3.5 }) writer.Write(value); // Elbow.
        foreach (double value in new[] { 1.25, 2.5, matchingAnchor ? 3.75 : 4 }) writer.Write(value);
        writer.Write(new byte[32]); // Leader fields through m_extraData.
        writer.Write(straight);
        if (referenceLabel != null) writer.Write(OwnLayoutTestSupport.Text(referenceLabel));
        foreach (double value in new[] { left, 0.25, 0.375, 0.5 }) writer.Write(value);
        if (drawnIn != 0)
        {
            writer.Write(1); // One region of the view layout.
            writer.Write(new byte[3 * 8]);
            writer.Write(0); // The dimension of the split.
            writer.Write(drawnIn);
            writer.Write(1); // The start of the view's data.
        }
        uint size = (uint)(stream.Position + 4 - 16);
        writer.Write(size);
        stream.Position = 8;
        writer.Write(size);

        var shipped = referenceLabel == null ? null : OwnLayoutTestSupport.Shipped();
        using var file = shipped == null ? null : OwnLayoutTestSupport.UseFile(OwnLayoutTestSupport.WithFields(shipped, 2249,
            fields => [.. fields, OwnLayoutTestSupport.Field("m_referenceLabel", 8, 96)]), 4, shipped);
        Assert.True(TfBlockDeserializer.TryExtractSectionViewdata(stream.ToArray(), 0, size, sectionClass, out var section));
        Assert.Equal(drawnIn == 0 ? (int?)null : drawnIn, section.CreationViewId);
        Assert.Equal(312, section.ParentViewId);
        Assert.Equal(hasCrop ? (left, 0.25, 0.375, 0.5) : ((double, double, double, double)?)null, section.AnnotationCrop);
        bool hasCallout = calloutView == section.ParentViewId && (straight || matchingAnchor);
        Assert.Equal(hasCallout ? new[] { 1.25, 2.5, 3.75 } : null, section.CalloutHead);
        Assert.Equal(hasCallout && !straight ? new[] { 1.25, 2d, 3.5 } : null, section.CalloutElbow);
        Assert.Equal(reference ? 345 : (int?)null, section.ReferencedViewId);
        if (reference && boundaryActive)
        {
            var boundary = Assert.IsType<ViewCropFrame>(section.ReferenceBoundary);
            Assert.Equal((1d, 2d, 3d), (boundary.OriginX, boundary.OriginY, boundary.OriginZ));
            Assert.Equal((4d, 5d, 6d, 9d), (boundary.X0, boundary.Y0, boundary.X1, boundary.Y1));
        }
        else
        {
            Assert.Null(section.ReferenceBoundary);
        }

        // A pointer to an object the viewer carries, or a null one when it is not drawn in a view.
        void WritePointer(ushort pointedClass)
        {
            if (drawnIn == 0)
            {
                writer.Write(0u);
                return;
            }
            writer.Write(uint.MaxValue);
            writer.Write(pointedClass);
        }
    }

    [Fact]
    public void CropContentRect_OffsetsOriginRelativeCropByViewOrigin()
    {
        // The Main Stair Detail crop from the sample file: origin-relative view feet plus the view
        // origin's projection on the basis rows, in millimetres (probed from rac_basic_sample_project.rvt).
        var crop = new ViewCropFrame(40.5470, -23.9636, 12.1369, [0, 1, 0], [0, 0, 1], [-1, 0, 0],
            11.9093, -12.3500, 35.2041, 2.1365, true);

        var (x0, y0, x1, y1) = SheetComposer.CropContentRect(crop);

        Assert.Equal((-23.9636 + 11.9093) * 304.8, x0, 3);
        Assert.Equal((-23.9636 + 35.2041) * 304.8, x1, 3);
        Assert.Equal((12.1369 - 12.3500) * 304.8, y0, 3);
        Assert.Equal((12.1369 + 2.1365) * 304.8, y1, 3);
    }

    [SkippableFact]
    public void SampleFile_StairDetailClipLandsOnItsFrame()
    {
        // End to end on the sample model: the detail's absolute crop edges map through DrawContent's
        // (content - Min) / scale + origin mapping exactly onto the TryCropFrame frame corners. With the
        // origin-relative rectangle the clip used to miss the frame by origin / scale (365 mm at 1:20).
        string? path = TestFiles.TryFind("Test_2022.rvt") ?? TestFiles.TryFind("rac_basic_sample_project.rvt");
        if (path == null) throw new SkipException("Private fixture 'Test_2022.rvt' is not available.");
        var document = RvtDocument.Open(path);
        Element? view = null;
        foreach (var e in document.Elements)
            if (e.CategoryId == (int)BuiltInCategory.OST_Views && e.Name == "Main Stair Detail") view = e;
        if (view?.ViewCrop is not { Active: true } crop) throw new SkipException("Main Stair Detail has no crop.");
        Assert.True(SheetComposer.ViewBasisMatches(view, crop));
        Element? viewport = null;
        foreach (var e in document.Elements)
            if (e.CategoryId == (int)BuiltInCategory.OST_Viewports && e.ViewportViewId == view.Id) viewport = e;
        int scale = view.LookupParameter(BuiltInParameter.VIEW_SCALE)?.Value is int value && value > 0
            ? value : viewport?.ViewportScale ?? 100;
        double centerX = viewport?.ViewportOffset is { Length: >= 2 } offset ? offset[0] * 304.8 : 0;
        double centerY = viewport?.ViewportOffset is { Length: >= 2 } off ? off[1] * 304.8 : 0;

        var content = ElevationPrinter.Collect(document, "section", false, view, null);
        Assert.NotNull(content);
        Assert.True(SheetComposer.TryCropFrame(centerX, centerY, scale, crop, content!.MinX, content.MinY,
            out double frameX, out double frameY, out _, out _, out double originX, out double originY));
        var (x0, y0, x1, y1) = SheetComposer.CropContentRect(crop);
        Assert.Equal(frameX, originX + (x0 - content.MinX) / scale, 6);
        Assert.Equal(frameY, originY + (y0 - content.MinY) / scale, 6);
        Assert.Equal(frameX + (x1 - x0) / scale, originX + (x1 - content.MinX) / scale, 6);
    }

    [SkippableFact]
    public void SampleFile_WallRoofDetailCropMatchesFile()
    {
        // The Typical Wall Roof Connection detail: its file crop (660 x 837 mm at roof height) is the detail's
        // true extent, while the old plane-origin window sat floors below it and showed the wrong slice.
        // Its annotation crop extends one inch from the model crop and the grid has authored ends.
        string? path = TestFiles.TryFind("Test_2022.rvt") ?? TestFiles.TryFind("rac_basic_sample_project.rvt");
        if (path == null) throw new SkipException("Private fixture 'Test_2022.rvt' is not available.");
        var document = RvtDocument.Open(path);
        Element? view = null;
        foreach (var e in document.Elements)
            if (e.CategoryId == (int)BuiltInCategory.OST_Views && e.Name == "Typical Wall Roof Connection") view = e;
        if (view?.ViewCrop is not { Active: true } crop) throw new SkipException("Typical Wall Roof Connection has no crop.");
        Assert.True(SheetComposer.ViewBasisMatches(view, crop));
        Assert.Equal(660, (crop.X1 - crop.X0) * 304.8, 0);
        Assert.Equal(837, (crop.Y1 - crop.Y0) * 304.8, 0);
        Element? viewport = null;
        foreach (var e in document.Elements)
            if (e.CategoryId == (int)BuiltInCategory.OST_Viewports && e.ViewportViewId == view.Id) viewport = e;
        int scale = view.LookupParameter(BuiltInParameter.VIEW_SCALE)?.Value is int value && value > 0
            ? value : viewport?.ViewportScale ?? 100;
        double centerX = viewport?.ViewportOffset is { Length: >= 2 } offset ? offset[0] * 304.8 : 0;
        double centerY = viewport?.ViewportOffset is { Length: >= 2 } off ? off[1] * 304.8 : 0;

        Assert.NotNull(view.ViewAnnotationCrop);
        Assert.Equal((1.0 / 12, 1.0 / 12, 1.0 / 12, 1.0 / 12), view.ViewAnnotationCrop.Value);
        var cropRect = SheetComposer.CropContentRect(crop);
        var content = ElevationPrinter.Collect(document, "section", false, view, null, isDetail: true,
            cropWindow: cropRect, viewportScale: scale);
        Assert.NotNull(content);
        var roof = Assert.Single(content.Levels, level => level.Label == "Roof Line");
        Assert.True(content.NativeLevels!.ContainsKey(roof.Y));
        var grid = Assert.Single(content.Grids, datum => datum.Name == "A");
        Assert.True(content.NativeGrids!.ContainsKey(grid.X));
        Assert.NotNull(view.SectionCallout);
        Assert.Equal("Typ. Wall Section", document.GetElement(view.SectionCallout.Value.ParentId)?.Name);
        Assert.NotEmpty(content.Insulation!);
        Assert.Equal(2, content.DetailBreaks!.Count);
        Assert.Contains(content.LayerHatches!, hatch => hatch.Grids is [{ Target: 0, Segments.Length: 0 }]);
        Assert.True(SheetComposer.TryCropFrame(centerX, centerY, scale, crop, content.MinX, content.MinY,
            out double frameX, out double frameY, out _, out _, out double originX, out double originY));
        var (x0, y0, x1, y1) = cropRect;
        Assert.Equal(frameX, originX + (x0 - content.MinX) / scale, 6);
        Assert.Equal(frameY, originY + (y0 - content.MinY) / scale, 6);
        Assert.Equal(frameX + (x1 - x0) / scale, originX + (x1 - content.MinX) / scale, 6);
    }

    [SkippableFact]
    public void SampleFile_WallRoofDetailCropWindowKeepsInCropEdges()
    {
        // Filtering by the file crop rectangle at collection (not just at draw time) keeps the occlusion
        // pass tight: the whole-model pass starves the crop slice (18 edges touch it), while the file's
        // own crop window keeps the dense in-crop construction linework, bounded by the crop.
        string? path = TestFiles.TryFind("Test_2022.rvt") ?? TestFiles.TryFind("rac_basic_sample_project.rvt");
        if (path == null) throw new SkipException("Private fixture 'Test_2022.rvt' is not available.");
        var document = RvtDocument.Open(path);
        Element? view = null;
        foreach (var e in document.Elements)
            if (e.CategoryId == (int)BuiltInCategory.OST_Views && e.Name == "Typical Wall Roof Connection") view = e;
        if (view?.ViewCrop is not { Active: true } crop) throw new SkipException("Typical Wall Roof Connection has no crop.");
        Assert.True(SheetComposer.ViewBasisMatches(view, crop));
        var (x0, y0, x1, y1) = SheetComposer.CropContentRect(crop);

        var content = ElevationPrinter.Collect(document, "section", false, view, null, isDetail: true,
            cropWindow: (x0, y0, x1, y1));

        Assert.NotNull(content);
        // Datum heads have their own annotation extents. Check the collected construction edges.
        Assert.All(content.Edges, edge =>
        {
            Assert.InRange(edge.X1, x0 - 25, x1 + 25);
            Assert.InRange(edge.X2, x0 - 25, x1 + 25);
            Assert.InRange(edge.Y1, y0 - 25, y1 + 25);
            Assert.InRange(edge.Y2, y0 - 25, y1 + 25);
        });
        Assert.True(content.Edges.Count > 18, $"Crop slice starved: {content.Edges.Count} edges.");
    }

    [SkippableFact]
    public void SampleFile_ViewportTitleLineMatchesReference()
    {
        // The South viewport's title extension line: the file stores its origin on the sheet and its length
        // (m_labelOrigin, m_labelLength). Probed from rac_basic_sample_project.rvt and cross-checked against
        // rvt-prt's viewports.py plus the reference export itself, where the line inks at x102.9..1588.1,
        // y579.4: (0.1273 * 304.8 - 2.5) * 72/25.4 = 102.9 and (0.1273 + 1.719) maps to 1587.9.
        string? path = TestFiles.TryFind("Test_2022.rvt") ?? TestFiles.TryFind("rac_basic_sample_project.rvt");
        if (path == null) throw new SkipException("Private fixture 'Test_2022.rvt' is not available.");
        var document = RvtDocument.Open(path);
        Element? view = null;
        foreach (var e in document.Elements)
            if (e.CategoryId == (int)BuiltInCategory.OST_Views && e.Name == "South") view = e;
        Assert.NotNull(view);
        Element? viewport = null;
        foreach (var e in document.Elements)
            if (e.CategoryId == (int)BuiltInCategory.OST_Viewports && e.ViewportViewId == view!.Id) viewport = e;
        Assert.NotNull(viewport);
        Assert.NotNull(viewport!.ViewportLabelOrigin);
        Assert.Equal(0.1273, viewport.ViewportLabelOrigin![0], 3);
        Assert.Equal(1.2749, viewport.ViewportLabelOrigin[1], 3);
        Assert.NotNull(viewport.ViewportLabelLength);
        Assert.Equal(1.719, viewport.ViewportLabelLength.Value, 3);
    }

    [SkippableFact]
    public void SampleFile_StairDetailTitleLineMatchesReference()
    {
        // The Main Stair Detail viewport's title line, same record: origin (1.1061, 0.8355) ft, length 1.126 ft.
        string? path = TestFiles.TryFind("Test_2022.rvt") ?? TestFiles.TryFind("rac_basic_sample_project.rvt");
        if (path == null) throw new SkipException("Private fixture 'Test_2022.rvt' is not available.");
        var document = RvtDocument.Open(path);
        Element? view = null;
        foreach (var e in document.Elements)
            if (e.CategoryId == (int)BuiltInCategory.OST_Views && e.Name == "Main Stair Detail") view = e;
        Assert.NotNull(view);
        Element? viewport = null;
        foreach (var e in document.Elements)
            if (e.CategoryId == (int)BuiltInCategory.OST_Viewports && e.ViewportViewId == view!.Id) viewport = e;
        Assert.NotNull(viewport);
        Assert.NotNull(viewport!.ViewportLabelOrigin);
        Assert.Equal(1.1061, viewport.ViewportLabelOrigin![0], 3);
        Assert.Equal(0.8354998, viewport.ViewportLabelOrigin[1], 6);
        Assert.NotNull(viewport.ViewportLabelLength);
        Assert.Equal(1.126, viewport.ViewportLabelLength.Value, 3);
    }

    [Fact]
    public void TryCropFrame_MapsCropToSheetAtTrueScale()
    {
        // View 312 on A102: crop -39.855..74.27 x -63.253..22.326 ft at 1:100, viewport centre from its offset.
        var crop = new ViewCropFrame(0, 0, 0, [1, 0, 0], [0, 1, 0], [0, 0, -1],
            -39.855, -63.25313010110109, 74.2701626513909, 22.32640997306359, true);
        double centerX = 0.5920986668670893 * 304.8, centerY = 1.485536794211 * 304.8;
        double contentMinX = -5000, contentMinY = -20000;

        bool ok = SheetComposer.TryCropFrame(centerX, centerY, 100, crop, contentMinX, contentMinY,
            out double frameX, out double frameY, out double frameW, out double frameH,
            out double originX, out double originY);

        Assert.True(ok);
        double k = 304.8 / 100;
        Assert.Equal((74.2701626513909 - -39.855) * k, frameW, 6);
        Assert.Equal((22.32640997306359 - -63.25313010110109) * k, frameH, 6);
        // The crop corner lands on offset + crop / scale ...
        Assert.Equal(centerX + -39.855 * k, frameX, 6);
        Assert.Equal(centerY + -63.25313010110109 * k, frameY, 6);
        // ... and DrawContent's origin maps content millimetres onto the same points.
        double cropModelX = (-39.855 + 0) * 304.8, cropModelY = (-63.25313010110109 + 0) * 304.8;
        Assert.Equal(frameX, originX + (cropModelX - contentMinX) / 100, 6);
        Assert.Equal(frameY, originY + (cropModelY - contentMinY) / 100, 6);
    }

    [Fact]
    public void TryCropFrame_RejectsRotatedBasis()
    {
        var crop = new ViewCropFrame(0, 0, 0, [0.7986, -0.6018, 0], [0.6018, 0.7986, 0], [0, 0, -1],
            -122.0, -196.0, 190.0, 106.0, true);

        bool ok = SheetComposer.TryCropFrame(0, 0, 100, crop, 0, 0,
            out _, out _, out _, out _, out _, out _);

        Assert.False(ok);
    }

    [Theory]
    [InlineData(-280, 85.76, true)]
    [InlineData(-400, -34.24, true)]
    [InlineData(-430, -64.24, false)]
    public void CroppedDetailUsesTheMappedFrameToDetermineSheetOverlap(
        double viewportY, double frameY, bool overlaps)
    {
        var crop = new ViewCropFrame(0, 0, 0, [0, -1, 0], [0, 0, 1], [1, 0, 0],
            -12, 12, 12, 14, true);
        Assert.True(SheetComposer.TryCropFrame(420, viewportY, 10, crop, 0, 0,
            out double x, out double y, out double width, out double height, out _, out _));
        Assert.Equal(frameY, y, 4);
        Assert.Equal(overlaps, SheetComposer.CropOverlapsSheet(x, y, width, height, 841, 594));
    }

    [Fact]
    public void TryCropFrame_MapsSectionBasisToSheet()
    {
        // A section looking along +x: right is -y, up is +z; content is already projected on those axes.
        var crop = new ViewCropFrame(10, 20, 5, [0, -1, 0], [0, 0, 1], [1, 0, 0],
            -70, -10, 80, 35, true);

        bool ok = SheetComposer.TryCropFrame(1000, 2000, 100, crop, -50000, -30000,
            out double frameX, out double frameY, out double frameW, out double frameH,
            out double originX, out double originY);

        Assert.True(ok);
        double k = 304.8 / 100;
        Assert.Equal(1000 + -70 * k, frameX, 6);
        Assert.Equal(2000 + -10 * k, frameY, 6);
        Assert.Equal(150 * k, frameW, 6);
        Assert.Equal(45 * k, frameH, 6);
        // The view origin in content units: (origin . right) and (origin . up), in millimetres.
        Assert.Equal(1000 + (-50000 - -20 * 304.8) / 100, originX, 6);
        Assert.Equal(2000 + (-30000 - 5 * 304.8) / 100, originY, 6);
        // The crop corner lands on the frame corner through DrawContent's mapping: the model point
        // at view (X0, Y0) is origin + X0 * right + Y0 * up, and its content coordinates are its dot
        // products with the basis rows.
        double cropModelX = (-70 + (10 * 0 + 20 * -1 + 5 * 0)) * 304.8;
        double cropModelY = (-10 + (10 * 0 + 20 * 0 + 5 * 1)) * 304.8;
        Assert.Equal(frameX, originX + (cropModelX - -50000) / 100, 6);
        Assert.Equal(frameY, originY + (cropModelY - -30000) / 100, 6);
    }

    [Fact]
    public void ViewBasisMatches_AcceptsTheDecodedPlane()
    {
        // View 8237 (a South-ish elevation): the decoded view plane equals the viewer basis.
        var view = new Element
        {
            Id = 8237,
            ViewOrigin = [-34.735, -2.5124, 3.937],
            ViewHorizontalDirection = [0, -1, 0],
            ViewVerticalDirection = [0, 0, 1],
            ViewDirection = [1, 0, 0],
        };
        var crop = new ViewCropFrame(-34.735, -2.5124, 3.937, [0, -1, 0], [0, 0, 1], [1, 0, 0],
            -78.0, -12.0, 73.0, 32.0, true);

        Assert.True(SheetComposer.ViewBasisMatches(view, crop));
    }

    [Fact]
    public void ViewBasisMatches_RejectsMismatchOrMissingPlane()
    {
        var view = new Element
        {
            Id = 8237,
            ViewOrigin = [-34.735, -2.5124, 3.937],
            ViewHorizontalDirection = [0, -1, 0],
            ViewVerticalDirection = [0, 0, 1],
            ViewDirection = [1, 0, 0],
        };
        var shifted = new ViewCropFrame(0, 0, 0, [0, -1, 0], [0, 0, 1], [1, 0, 0],
            -78.0, -12.0, 73.0, 32.0, true);
        var noPlane = new Element { Id = 312 };

        Assert.False(SheetComposer.ViewBasisMatches(view, shifted));
        Assert.False(SheetComposer.ViewBasisMatches(noPlane, shifted));
        Assert.False(SheetComposer.ViewBasisMatches(null, shifted));
    }
}
