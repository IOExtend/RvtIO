using System.Diagnostics;
using System.Text.RegularExpressions;
using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Pdf;
using RvtIO.Print;
using Xunit;

namespace RvtIO.Tests;

public class SolarStudyOverlayTests
{
    [Fact]
    public void DateDecodingRejectsCalendarAndClockValuesOutsideTheirRanges()
    {
        Assert.True(SolarStudyOverlay.TryDecodeDate(Packed(2024, 2, 29, 23, 59), out var leapDay));
        Assert.Equal(new DateTime(2024, 2, 29, 23, 59, 0), leapDay);
        Assert.False(SolarStudyOverlay.TryDecodeDate(Packed(2023, 2, 29, 23, 59), out _));
        Assert.False(SolarStudyOverlay.TryDecodeDate(Packed(2024, 2, 29, 24, 0), out _));
        Assert.False(SolarStudyOverlay.TryDecodeDate(Packed(2024, 2, 29, 23, 60), out _));
    }

    [Theory]
    [InlineData(2012, 2, 28, -8.17786)]
    [InlineData(2012, 2, 29, -8.17786)]
    [InlineData(2012, 3, 1, -7.79989)]
    [InlineData(2013, 2, 28, -8.26903)]
    [InlineData(2013, 3, 1, -7.51215)]
    [InlineData(2014, 3, 1, -7.60437)]
    [InlineData(2013, 8, 11, 15.20693)]
    [InlineData(2013, 12, 30, -23.15110)]
    [InlineData(2013, 12, 31, -23.15110)]
    [InlineData(2024, 12, 31, -23.19681)]
    public void DayGuideDeclinationFollowsNativeCalendarDates(int year, int month, int day, double expected)
    {
        double degrees = SolarStudyOverlay.GuideDeclination(new DateTime(year, month, day)) * 180 / Math.PI;
        Assert.InRange(degrees, expected - 0.01, expected + 0.01);
    }

    [Theory]
    [InlineData(12, -1.74824128, 0.00841152)]
    [InlineData(464, -2.42524754, 0.83929242)]
    [InlineData(467, -1.69830610, 0.32784892)]
    public void ActiveSunMatchesTheNativeFixedHourStudy(int frame, double azimuth, double altitude)
    {
        var camera = new ViewCropFrame(0, 0, 10, [1, 0, 0], [0, 1, 0], [0, 0, -1],
            -80, -80, 80, 80, false);
        var overlay = CreateLitStudy(camera, Packed(2013, 3, 1, 6, 31), Packed(2014, 3, 1, 17, 49),
            frame, (0.7367558371443657, -1.2397684542153908, -5));
        var sun = overlay.ModelSunDirection!.Value;

        // These active-frame directions come from Revit's public fixed-hour study output.
        const double tolerance = 0.00008;
        Assert.InRange(Math.Atan2(sun.X, sun.Y), azimuth - tolerance, azimuth + tolerance);
        Assert.InRange(Math.Asin(sun.Z), altitude - tolerance, altitude + tolerance);
    }

    [Fact]
    public void DrawsTheSavedMultiDayStudyWithTheActiveFrameDate()
    {
        const int annotationId = 20;
        var camera = new ViewCropFrame(0, 0, 10, [1, 0, 0], [0, 1, 0], [0, 0, -1], -80, -80, 80, 80, false);
        var ground = new Element { Id = 30 };
        ground.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.LEVEL_ELEV, "LEVEL_ELEV", StorageType.Double, 0d));
        var view = new Element
        {
            Id = 10,
            ViewCrop = camera,
            OrthographicModelBounds = new([0, 0, 0], [[1, 0, 0], [0, 1, 0], [0, 0, 1]],
                [50, -50, 50, -50, 20, -20], [true, true, true, true, true, true]),
            SolarStudy = new([-20, -20, 0, 20, 20, 15], 150, ground.Id, annotationId,
                Packed(2024, 3, 18, 8, 0), Packed(2024, 3, 24, 14, 0), 3, 8),
        };
        var info = new RevitFileInfo
        {
            Elements = [view, ground],
            SharedTransformIsActiveLocation = true,
            SharedTransform = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0],
            SiteLatitudeRadians = 0,
            SiteLongitudeRadians = 0,
            SiteTimeZoneHours = 0,
        };
        var document = RvtDocument.FromInfo(info);
        var page = new PdfDocument().AddPage(new PdfPageSize(300, 300));

        Assert.NotNull(ShadedViewport.Render(page, document, view, 150, 150, 200));
        Assert.Contains("(Mar 18) Tj", page.Content);
        Assert.Contains("(Mar 19) Tj", page.Content);
        Assert.Contains("(Mar 24) Tj", page.Content);
        Assert.Contains("(N) Tj", page.Content);
        var raster = Assert.IsType<PdfRasterImage>(Assert.Single(page.Images));
        int center = 3 * (raster.Width * (raster.Height / 2) + raster.Width / 2);
        Assert.True(raster.Rgb[center] > raster.Rgb[center + 1] && raster.Rgb[center + 1] > raster.Rgb[center + 2]);

        info.ViewHiddenElements = new Dictionary<int, HashSet<int>> { [view.Id] = [annotationId] };
        var hiddenDocument = RvtDocument.FromInfo(info);
        var pageWithoutStudy = new PdfDocument().AddPage(new PdfPageSize(300, 300));
        Assert.Null(ShadedViewport.Render(pageWithoutStudy, hiddenDocument, view, 150, 150, 200));
    }

    [Fact]
    public void ActiveDayDoesNotExtendAGuideOutsideTheStudyHours()
    {
        var camera = new ViewCropFrame(0, 0, 10, [1, 0, 0], [0, 1, 0], [0, 0, -1], -80, -80, 80, 80, false);
        var ground = new Element { Id = 30 };
        ground.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.LEVEL_ELEV, "LEVEL_ELEV", StorageType.Double, 0d));
        var view = new Element
        {
            Id = 10,
            SolarStudy = new([-20, -20, 0, 20, 20, 15], 150, ground.Id, 20,
                Packed(2024, 3, 1, 12, 0), Packed(2024, 7, 1, 13, 0), 3, 101),
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [view, ground],
            SharedTransformIsActiveLocation = true,
            SharedTransform = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0],
            SiteLatitudeRadians = 0,
            SiteLongitudeRadians = 0,
            SiteTimeZoneHours = 0,
        });
        var overlay = Assert.IsType<SolarStudyOverlay>(SolarStudyOverlay.Create(document, view, camera, 1,
            point => (point[0], point[1], 10 - point[2])));
        var rgb = new byte[15 * 18 * 3];
        Array.Fill(rgb, byte.MaxValue);

        // At this latitude the April 20 declination passes through this morning patch.
        overlay.Paint(rgb, 15, 18, overlay.Radius * 0.76, overlay.Radius * 0.25, 0.23, 0.23);

        Assert.All(rgb, channel => Assert.Equal(byte.MaxValue, channel));
    }

    [Theory]
    [InlineData(0.8, false, null, false)]
    [InlineData(-0.8, true, null, false)]
    [InlineData(0.8, false, 30, false)]
    [InlineData(-0.8, true, 30, false)]
    [InlineData(0.8, false, 30, true)]
    [InlineData(-0.8, true, 30, true)]
    public void ShadesExposedDomeWithTheTransmissionOfEachPass(double east, bool unlit,
        int? sunlightIntensity, bool twoPasses)
    {
        var camera = new ViewCropFrame(0, 0, 10, [1, 0, 0], [0, 1, 0], [0, 0, -1], -80, -80, 80, 80, false);
        var ground = new Element { Id = 30 };
        ground.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.LEVEL_ELEV, "LEVEL_ELEV", StorageType.Double, 0d));
        var view = new Element
        {
            Id = 10,
            SolarStudy = new([-20, -20, 0, 20, 20, 15], 150, ground.Id, 20,
                Packed(2024, 3, 18, 7, 0), Packed(2024, twoPasses ? 12 : 4, 20, 17, 0), 3, 1,
                SunlightIntensity: sunlightIntensity),
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [view, ground],
            SharedTransformIsActiveLocation = true,
            SharedTransform = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0],
            SiteLatitudeRadians = 0,
            SiteLongitudeRadians = 0,
            SiteTimeZoneHours = 0,
        });
        var overlay = Assert.IsType<SolarStudyOverlay>(SolarStudyOverlay.Create(document, view, camera, 1,
            point => (point[0], point[1], 10 - point[2])));
        byte[] background = [255, 255, 255];

        overlay.Paint(background, 1, 1, overlay.X + east * overlay.Radius - 0.5,
            overlay.Y + 0.1 * overlay.Radius + 0.5, 1, 1);

        if (sunlightIntensity.HasValue)
        {
            byte[] terrain = [79, 95, 63];
            overlay.Paint(terrain, 1, 1, overlay.X + east * overlay.Radius - 0.5,
                overlay.Y + 0.1 * overlay.Radius + 0.5, 1, 1);
            double transmission = twoPasses ? 0.25 : 0.5;
            Assert.Equal((int)Math.Round(176 * transmission), background[0] - terrain[0], tolerance: 1);
            Assert.Equal((int)Math.Round(160 * transmission), background[1] - terrain[1], tolerance: 1);
            Assert.Equal((int)Math.Round(192 * transmission), background[2] - terrain[2], tolerance: 1);
            if (unlit)
                Assert.InRange(background[0], twoPasses ? 103 : 153, twoPasses ? 115 : 165);
            else
                Assert.InRange(background[0], 245, 254);

            byte[] inShadow = [255, 255, 255];
            overlay.Paint(inShadow, 1, 1, overlay.X + east * overlay.Radius - 0.5,
                overlay.Y + 0.1 * overlay.Radius + 0.5, 1, 1, surfaceShadows: [true], shadowMultiplier: 0.5);
            double transmittedRed = 255 * transmission;
            double expectedRed = transmittedRed + (background[0] - transmittedRed) * 0.5;
            Assert.InRange((double)inShadow[0], expectedRed - 1, expectedRed + 1);
        }
        else if (unlit)
            Assert.Equal(new byte[] { 135, 105, 62 }, background);
        else
        {
            Assert.InRange(background[0], 230, 254);
            Assert.InRange(background[2], 0, 90);
        }
    }

    [Fact]
    public void CompassRingAndAxesUseTheirGroundPlaneDepthAtEachPoint()
    {
        var camera = new ViewCropFrame(0, 0, 10, [1, 0, 0], [0, 0.6, 0.8], [0, 0.8, -0.6],
            -80, -80, 80, 80, false);
        var ground = new Element { Id = 30 };
        ground.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.LEVEL_ELEV, "LEVEL_ELEV", StorageType.Double, 0d));
        var view = new Element
        {
            Id = 10,
            SolarStudy = new([-20, -20, 0, 20, 20, 15], 150, ground.Id, 20, 0, 0, 0, 0),
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [view, ground],
            SharedTransformIsActiveLocation = true,
            SharedTransform = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0],
        });
        var overlay = Assert.IsType<SolarStudyOverlay>(SolarStudyOverlay.Create(document, view, camera, 1,
            point => (point[0], 0.6 * point[1] + 0.8 * point[2], 0.8 * point[1] - 0.6 * (point[2] - 10))));
        byte[] nearerRing = [24, 48, 72], fartherRing = [24, 48, 72], openBackground = [24, 48, 72];
        double ringY = overlay.Radius * 1.025 * 0.6;

        overlay.Paint(nearerRing, 1, 1, 0.15, -ringY + 0.05, 0.1, 0.1, [6]);
        overlay.Paint(fartherRing, 1, 1, 0.15, ringY + 0.05, 0.1, 0.1, [6]);
        overlay.Paint(openBackground, 1, 1, 0.15, ringY + 0.05, 0.1, 0.1, [double.PositiveInfinity]);

        Assert.Equal(new byte[] { 24, 48, 72 }, fartherRing);
        Assert.Equal(new byte[] { 138, 138, 138 }, nearerRing);
        Assert.Equal(new byte[] { 138, 138, 138 }, openBackground);

        // Sample on either side of the former sector boundaries, away from the tick strokes.
        Assert.Equal(new byte[] { 138, 138, 138 }, SampleSector(-0.5));
        Assert.Equal(new byte[] { 69, 69, 69 }, SampleSector(-0.5, shaded: true));
        Assert.Equal(new byte[] { 160, 192, 224 }, SampleSector(14.5));
        Assert.Equal(new byte[] { 102, 102, 102 }, SampleSector(4));
        Assert.Equal(new byte[] { 102, 102, 102 }, SampleSector(19));
        Assert.Equal(new byte[] { 102, 102, 102 }, SampleSector(-1, 1.09));
        Assert.Equal(new byte[] { 64, 128, 192 }, SampleSector(4, 1.09));
        Assert.Equal(new byte[] { 64, 128, 192 }, SampleSector(-1, 0.985));

        Assert.Equal(new byte[] { 102, 102, 102 }, SampleAxis(0.7, double.PositiveInfinity));
        Assert.Equal(new byte[] { 102, 102, 102 }, SampleAxis(-0.7, 6));
        Assert.Equal(new byte[] { 64, 128, 192 }, SampleAxis(0.7, 6));
        Assert.Equal(new byte[] { 102, 102, 102 }, SampleAxis(1.095, double.PositiveInfinity));
        Assert.Equal(new byte[] { 64, 128, 192 }, SampleAxis(1.105, double.PositiveInfinity));
        Assert.Equal(new byte[] { 64, 128, 192 }, SampleAxis(0.7, double.PositiveInfinity, offset: 0.08));

        byte[] SampleAxis(double radiusFraction, double depth, double offset = 0)
        {
            byte[] pixel = [64, 128, 192];
            double y = 0.6 * radiusFraction * overlay.Radius;
            overlay.Paint(pixel, 1, 1, offset - 0.01, y + 0.01, 0.02, 0.02, [depth]);
            return pixel;
        }

        byte[] SampleSector(double azimuth, double radiusFraction = 1.025, bool shaded = false)
        {
            double angle = azimuth * Math.PI / 180;
            double radius = overlay.Radius * radiusFraction;
            double x = -radius * Math.Sin(angle), y = 0.6 * radius * Math.Cos(angle);
            byte[] pixel = [64, 128, 192];
            overlay.Paint(pixel, 1, 1, x - 0.025, y + 0.025, 0.05, 0.05,
                shadowMultiplier: 0.5, shadedAt: (_, _, depth) => shaded && depth > 6);
            return pixel;
        }
    }

    [Fact]
    public void ClipsSolarGuidesBehindOpaqueModelSurfaces()
    {
        var camera = new ViewCropFrame(0, -10, 0, [1, 0, 0], [0, 0, 1], [0, 1, 0],
            -80, -80, 80, 80, false);
        var overlay = CreateLitStudy(camera, Packed(2024, 1, 1, 6, 0), Packed(2024, 12, 31, 18, 0), frame: 0);
        const int columns = 480, rows = 250;
        double step = 2 * overlay.Radius / columns;
        double left = overlay.X - overlay.Radius, top = overlay.Y + overlay.Radius;
        var rgb = new byte[columns * rows * 3];
        var occluded = new byte[rgb.Length];
        Array.Fill(rgb, byte.MaxValue);
        Array.Fill(occluded, byte.MaxValue);
        var depth = new double[columns * rows];
        Array.Fill(depth, -1000);

        overlay.Paint(rgb, columns, rows, left, top, step, step);
        overlay.Paint(occluded, columns, rows, left, top, step, step, depth);

        var guidePixels = Enumerable.Range(0, depth.Length)
            .Where(i => rgb[3 * i] == 254 && rgb[3 * i + 1] == 162 && rgb[3 * i + 2] == 4).ToList();
        Assert.NotEmpty(guidePixels);
        Assert.All(guidePixels, i => Assert.False(
            occluded[3 * i] == 254 && occluded[3 * i + 1] == 162 && occluded[3 * i + 2] == 4));
    }

    [Fact]
    public void CompoundsTransmissionWhenBothSidesOfTheBandOverlap()
    {
        var camera = new ViewCropFrame(0, -10, 0, [1, 0, 0], [0, 0, 1], [0, 1, 0],
            -80, -80, 80, 80, false);
        var overlay = CreateLitStudy(camera, Packed(2024, 1, 1, 6, 0), Packed(2024, 12, 31, 18, 0), frame: 2);
        byte[] lightPaper = [255, 255, 255], darkPaper = [64, 64, 64];
        double x = overlay.X + overlay.Radius * 0.94, y = overlay.Y + overlay.Radius * 0.15;

        overlay.Paint(lightPaper, 1, 1, x - 0.05, y + 0.05, 0.1, 0.1);
        overlay.Paint(darkPaper, 1, 1, x - 0.05, y + 0.05, 0.1, 0.1);

        // Two seasonal passes on each side transmit one sixteenth of the background.
        Assert.InRange(lightPaper[2] - darkPaper[2], 11, 13);
    }

    [Fact]
    public void DrawsBothSidesOfTheBandInFrontOfTheSunMarker()
    {
        double[] right = [0.42640802, 0.90453094, 0];
        double[] up = [-0.74518096, 0.35128832, 0.56683490];
        double[] look = [-0.51271975, 0.24170296, -0.82383140];
        var camera = new ViewCropFrame(0, 0, 10, right, up, look, -80, -80, 80, 80, false);
        var overlay = CreateLitStudy(camera, Packed(2013, 3, 1, 6, 31), Packed(2014, 3, 1, 17, 49),
            467, (0.7367558371443657, -1.2397684542153908, -5));
        var sun = overlay.ModelSunDirection!.Value;
        double x = overlay.X + overlay.Radius * (sun.X * right[0] + sun.Y * right[1] + sun.Z * right[2]);
        double y = overlay.Y + overlay.Radius * (sun.X * up[0] + sun.Y * up[1] + sun.Z * up[2]);
        byte[] twoSides = [255, 255, 255], nearOnly = [255, 255, 255];

        overlay.Paint(twoSides, 1, 1, x - 0.0167 * overlay.Radius - 0.025,
            y + 0.0015 * overlay.Radius + 0.025, 0.05, 0.05);
        overlay.Paint(nearOnly, 1, 1, x - 0.025, y + 0.0015 * overlay.Radius + 0.025, 0.05, 0.05);

        Assert.InRange(twoSides[0], 155, 175);
        Assert.InRange(twoSides[1], 115, 135);
        Assert.InRange(twoSides[2], 4, 8);
        Assert.InRange(nearOnly[0], 245, 254);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheSunMarkerDrawsTheMeridianWhenTheViewShowsEdges(bool showEdges)
    {
        var camera = new ViewCropFrame(0, 0, 10, [1, 0, 0], [0, 1, 0], [0, 0, -1],
            -80, -80, 80, 80, false);
        var overlay = CreateLitStudy(camera, Packed(2024, 3, 18, 7, 0), Packed(2024, 4, 20, 17, 0),
            frame: 3, showEdges: showEdges);
        var sun = overlay.ModelSunDirection!.Value;
        double x = overlay.X + overlay.Radius * sun.X;
        double y = overlay.Y + overlay.Radius * sun.Y;
        byte[] seam = [255, 255, 255], hemisphere = [255, 255, 255];

        overlay.Paint(seam, 1, 1, x - 0.025, y + 0.025, 0.05, 0.05);
        overlay.Paint(hemisphere, 1, 1, x - 0.025, y + overlay.Radius * 0.02 + 0.025, 0.05, 0.05);

        if (showEdges)
        {
            Assert.True(hemisphere[1] - seam[1] > 40);
            Assert.True(hemisphere[2] - seam[2] > 30);
        }
        else
        {
            Assert.Equal(hemisphere, seam);
        }
    }

    [Fact]
    public void LabelsBothStudyBoundaryDatesWhenOnlyTheYearsDiffer() =>
        Assert.Equal(2, Regex.Matches(BoundaryDateLabels(), @"\(Mar 18\) Tj").Count);

    [Fact]
    public async Task LabelsTheStudyDatesInGlobalizationInvariantMode()
    {
        // The mode is fixed when a process starts, so the test assembly runs again and StartupHook draws the labels.
        string tests = typeof(SolarStudyOverlayTests).Assembly.Location;
        var start = new ProcessStartInfo(CliExitCodeTests.DotnetExecutable)
        { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        start.ArgumentList.Add(tests);
        start.Environment["DOTNET_STARTUP_HOOKS"] = tests;
        start.Environment["DOTNET_SYSTEM_GLOBALIZATION_INVARIANT"] = "1";
        start.Environment["DOTNET_SYSTEM_GLOBALIZATION_PREDEFINED_CULTURES_ONLY"] = "1";
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await process.WaitForExitAsync(timeout.Token);

        Assert.True(process.ExitCode == 0, await error);
        Assert.Equal(2, Regex.Matches(await output, @"\(Mar 18\) Tj").Count);
    }

    internal static string BoundaryDateLabels()
    {
        var camera = new ViewCropFrame(0, 0, 10, [1, 0, 0], [0, 1, 0], [0, 0, -1],
            -80, -80, 80, 80, false);
        var overlay = CreateLitStudy(camera, Packed(2024, 3, 18, 7, 0), Packed(2025, 3, 18, 17, 0), frame: 1);
        var page = new PdfDocument().AddPage(new PdfPageSize(300, 300));

        overlay.DrawLabels(page);

        return page.Content;
    }

    private static SolarStudyOverlay CreateLitStudy(ViewCropFrame camera, uint start, uint end, int frame,
        (double Latitude, double Longitude, double Zone) location = default, bool showEdges = false)
    {
        var ground = new Element { Id = 30 };
        ground.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.LEVEL_ELEV, "LEVEL_ELEV", StorageType.Double, 0d));
        var view = new Element
        {
            Id = 10,
            SolarStudy = new([-20, -20, 0, 20, 20, 15], 150, ground.Id, 20, start, end, 3, frame,
                ShowEdges: showEdges, SunlightIntensity: 30),
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [view, ground],
            SharedTransformIsActiveLocation = true,
            SharedTransform = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0],
            SiteLatitudeRadians = location.Latitude,
            SiteLongitudeRadians = location.Longitude,
            SiteTimeZoneHours = location.Zone,
        });
        static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
        return Assert.IsType<SolarStudyOverlay>(SolarStudyOverlay.Create(document, view, camera, 1,
            point => (Dot(point, camera.Right), Dot(point, camera.Up), Dot(point, camera.Look))));
    }

    private static uint Packed(int year, int month, int day, int hour, int minute) =>
        (uint)(year << 20 | month << 16 | day << 11 | hour << 6 | minute);
}
