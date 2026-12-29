using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Print;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The section marks of a plan (ElevationPrinter.SectionMarks): a detail section that shares the plane of the
/// building section marks the same cut, so only one mark is drawn.
/// </summary>
public class SectionMarkDedupeTests
{
    private static Element SectionView(int id, string name, double[] origin, int viewer) => new()
    {
        Id = id,
        CategoryId = (int)BuiltInCategory.OST_Views,
        NativeRootClassName = "DBViewSection",
        NativeRecordClass = 1016,
        Name = name,
        ViewOrigin = origin,
        ViewDirection = [1, 0, 0],
        ViewVerticalDirection = [0, 0, 1],
        ViewHorizontalDirection = [0, -1, 0],
        SectionViewerId = viewer,
    };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SectionMarks_ExtendsBothEndsAlongTheirOwnLegsOutsideAnUncroppedAnnotationView(bool annotationCrop)
    {
        const int plan = 200, viewer = 300;
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements =
            {
                new Element
                {
                    Id = plan, ViewAnnotationCropActive = annotationCrop,
                    ViewCrop = new(0, 0, 0, [1, 0, 0], [0, 1, 0], [0, 0, 1], -30, -30, 30, 30, true),
                },
                SectionView(100, "Jogged Section", [10, 0, 6], viewer),
            },
            SectionViews = new Dictionary<int, (int, double, IReadOnlyList<double[]>?)>
            {
                [viewer] = (-1, 0.01, [[10, 6, 0], [10, 0, 0], [14, 0, 0], [14, -5, 0]]),
            },
            SectionTraceOrigins = new Dictionary<int, (double, double)> { [viewer] = (10, 8) },
            DatumExtents = new Dictionary<int, TfBlockDeserializer.ViewDatumExtents>
            {
                [plan] = new(plan, [0, 0, -1], [],
                    new Dictionary<int, TfBlockDeserializer.SectionTraceExtent> { [viewer] = new(-4, 24, 3) }),
            },
        });

        var mark = Assert.Single(ElevationPrinter.SectionMarks(document, plan, 100));

        Assert.Equal(!annotationCrop, mark.UsesPlanExtent);
        Assert.Equal(new[] { 10.0, 10, 14, 14 }.Select(feet => feet * 304.8), mark.Points.Select(p => p.X));
        double[] expectedY = annotationCrop ? [6, 0, 0, -5] : [12, 0, 0, -16];
        for (int i = 0; i < expectedY.Length; i++)
            Assert.Equal(expectedY[i] * 304.8, mark.Points[i].Y, 8);
    }

    [Theory]
    [InlineData(1, 1, false, true, 1)]
    [InlineData(1, 8, false, true, 0)]
    // A coordination view shows the marks of every discipline.
    [InlineData(4095, 8, false, true, 1)]
    [InlineData(1, 1, true, true, 0)]
    // A section that saves no view axes of its own takes them from its crop frame.
    [InlineData(1, 1, false, false, 1)]
    public void SectionMarks_ListsTheSectionsThePlanShows(
        int planDiscipline, int sectionDiscipline, bool sectionsHidden, bool savedAxes, int expected)
    {
        const int plan = 200, viewer = 300;
        var planView = new Element { Id = plan };
        // The name of a section says nothing about whether a plan shows it.
        var section = SectionView(100, "Detail 1", [10, 0, 6], viewer);
        planView.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.VIEW_DISCIPLINE,
            nameof(BuiltInParameter.VIEW_DISCIPLINE), StorageType.Integer, planDiscipline));
        section.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.VIEW_DISCIPLINE,
            nameof(BuiltInParameter.VIEW_DISCIPLINE), StorageType.Integer, sectionDiscipline));
        if (!savedAxes)
        {
            section.ViewOrigin = null;
            section.ViewDirection = null;
            section.ViewVerticalDirection = null;
            section.ViewCrop = new(10, 0, 6, [0, -1, 0], [0, 0, 1], [1, 0, 0], -6, 0, 6, 10, true);
        }
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { planView, section },
            SectionViews = new Dictionary<int, (int, double, IReadOnlyList<double[]>?)>
            {
                [viewer] = (-1, 0.01, [[10, 6, 0], [10, -6, 0]]),
            },
            ViewHiddenCategories = sectionsHidden
                ? new Dictionary<int, HashSet<int>> { [plan] = [(int)BuiltInCategory.OST_Sections] } : null,
        });

        Assert.Equal(expected, ElevationPrinter.SectionMarks(document, plan, 100).Count);
    }

    [Theory]
    // The floor plan sees from 2 ft under its level at 0 ft up to 4 ft.
    [InlineData(-10, -3, 0)]
    [InlineData(-10, -1, 1)]
    [InlineData(3, 9, 1)]
    [InlineData(5, 9, 0)]
    // The reflected ceiling plan looks up, from 7 ft to its view depth at 12 ft, above its top at 9 ft.
    [InlineData(3, 6, 0, true)]
    [InlineData(10, 20, 1, true)]
    [InlineData(13, 20, 0, true)]
    public void SectionMarks_ListsASectionWhoseCropReachesTheViewRange(double bottom, double top, int expected,
        bool ceiling = false)
    {
        const int plan = 200, level = 10, viewer = 300;
        var section = SectionView(100, "Section", [10, 0, 0], viewer);
        section.ViewCrop = new(10, 0, 0, [0, -1, 0], [0, 0, 1], [1, 0, 0], -6, bottom, 6, top, true);
        var view = new Element { Id = plan };
        if (ceiling)
            view.NativeListFields = new(new Dictionary<string, int> { [RvtIO.Parsing.TfClassNames.Key("DBViewPlan", "m_planViewType")] = 2 });
        var floor = new Element { Id = level };
        floor.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.LEVEL_ELEV,
            nameof(BuiltInParameter.LEVEL_ELEV), StorageType.Double, 0.0));
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = { view, floor, section },
            SectionViews = new Dictionary<int, (int, double, IReadOnlyList<double[]>?)>
            {
                [viewer] = (-1, 0.01, [[10, 6, 0], [10, -6, 0]]),
            },
            PlanViewRanges = new Dictionary<int, (double[], int[])>
            {
                [plan] = (ceiling ? [7, 9, 7, 12, 0] : [1, 4, 0, -2, 0], [level, level, level, level, -1]),
            },
        });

        Assert.Equal(expected, ElevationPrinter.SectionMarks(document, plan, 100).Count);
    }

    [Fact]
    public void SectionMarks_DrawsOneMarkForOnePlane()
    {
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements =
            {
                SectionView(100, "Building Section", [10, -1.5, 6], 1000),
                SectionView(101, "Typ. Wall Section", [10, -1.5, 6], 1001),
                SectionView(102, "Longitudinal Section", [4, 8, 6], 1002),
            },
            SectionViews = new Dictionary<int, (int ParentViewId, double CoarserScale, IReadOnlyList<double[]>? FrontCut)>
            {
                [1000] = (-1, 0.01, new List<double[]> { new[] { 10.0, -1.5, 6.0 }, new[] { 10.0, 15.0, 6.0 } }),
                [1001] = (-1, 0.01, new List<double[]> { new[] { 10.0, -1.5, 6.0 }, new[] { 10.0, 15.0, 6.0 } }),
                [1002] = (-1, 0.01, new List<double[]> { new[] { 4.0, 8.0, 6.0 }, new[] { 20.0, 8.0, 6.0 } }),
            },
        });

        var marks = ElevationPrinter.SectionMarks(document);

        Assert.Equal(2, marks.Count);
        Assert.Contains(marks, mark => mark.Name == "Building Section");
        Assert.Contains(marks, mark => mark.Name == "Longitudinal Section");
    }

    [Fact]
    public void SectionMarks_ComparesTheSavedCutsOfSectionsItStretches()
    {
        const int plan = 200;
        var views = new[] { SectionView(100, "Section", [10, 0, 6], 1000), SectionView(101, "Detail 1", [10, 0, 6], 1001) };
        // The crops reach 15 ft along the trace past its first end, where the saved cut stops at 6 ft.
        foreach (var view in views) view.ViewCrop = new(10, 0, 0, [0, 1, 0], [0, 0, 1], [1, 0, 0], -6, 0, 15, 10, true);
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements =
            {
                new Element { Id = plan, ViewCrop = new(0, 0, 0, [1, 0, 0], [0, 1, 0], [0, 0, 1], -30, -30, 30, 30, false) },
                views[0], views[1],
            },
            SectionViews = new Dictionary<int, (int, double, IReadOnlyList<double[]>?)>
            {
                [1000] = (-1, 0.01, [[10, 6, 0], [10, -6, 0]]),
                [1001] = (-1, 0.01, [[10, 6, 0], [10, -6, 0]]),
            },
        });

        var mark = Assert.Single(ElevationPrinter.SectionMarks(document, plan, 100));

        Assert.Equal(15 * 304.8, mark.Points[0].Y, 6);
    }

    [Fact]
    public void SectionMarks_SkipsViewsWithoutAnExtentRecord()
    {
        // A section view with no decoded extent record (no viewer record) leaves no trace: the file
        // gives it no trace geometry, the way the Architectural Section draws none.
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements =
            {
                SectionView(100, "Building Section", [10, -1.5, 6], 1000),
                SectionView(103, "Architectural Section", [45, 0, 4], -1),
            },
            SectionViews = new Dictionary<int, (int ParentViewId, double CoarserScale, IReadOnlyList<double[]>? FrontCut)>
            {
                [1000] = (-1, 0.01, new List<double[]> { new[] { 10.0, -1.5, 6.0 }, new[] { 10.0, 15.0, 6.0 } }),
            },
        });

        var marks = ElevationPrinter.SectionMarks(document);

        Assert.Single(marks);
        Assert.Contains(marks, mark => mark.Name == "Building Section");
    }
}
