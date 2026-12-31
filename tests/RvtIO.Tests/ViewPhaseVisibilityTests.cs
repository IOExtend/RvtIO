using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>What a view leaves out for its phase, its phase filter and its design options.</summary>
public class ViewPhaseVisibilityTests
{
    private const int ViewId = 900, FilterId = 800, First = 10, Middle = 20, Last = 30;

    // PhaseFilterElem.m_phaseStatusPresentation of Revit's own filters, as every sample project stores them.
    private static int[] Presentation(string filter) => filter switch
    {
        "Show All" => [0, 0, 2, 2, 1, 2, 0],
        "Show Complete" => [0, 0, 1, 0, 1, 0, 0],
        "Show New" => [0, 0, 0, 0, 1, 0, 0],
        "Show Previous + Demo" => [0, 0, 2, 2, 0, 0, 0],
        "Show Previous Phase" => [0, 0, 2, 0, 0, 0, 0],
        _ => throw new ArgumentOutOfRangeException(nameof(filter)),
    };

    [Theory]
    // Existing: built before the view's phase and not demolished by it.
    [InlineData(First, -1, "Show All", false)]
    [InlineData(First, Last, "Show Complete", false)]
    [InlineData(First, -1, "Show New", true)]
    [InlineData(First, -1, "Show Previous Phase", false)]
    // New: built in the view's phase.
    [InlineData(Middle, -1, "Show New", false)]
    [InlineData(Middle, Last, "Show Complete", false)]
    [InlineData(Middle, -1, "Show Previous + Demo", true)]
    // Demolished in the view's phase.
    [InlineData(First, Middle, "Show All", false)]
    [InlineData(First, Middle, "Show Complete", true)]
    [InlineData(First, Middle, "Show Previous + Demo", false)]
    [InlineData(First, Middle, "Show Previous Phase", true)]
    // Temporary: built and demolished in the view's phase.
    [InlineData(Middle, Middle, "Show All", false)]
    [InlineData(Middle, Middle, "Show Complete", true)]
    [InlineData(Middle, Middle, "Show Previous + Demo", true)]
    // Not built yet, or demolished earlier: no filter shows it.
    [InlineData(Last, -1, "Show All", true)]
    [InlineData(First, First, "Show All", true)]
    // No phase: annotation, datums, views.
    [InlineData(-1, -1, "Show New", false)]
    public void ThePhaseFilterDecidesByTheElementsStatusInTheViewsPhase(int created, int demolished, string filter, bool leftOut)
    {
        var element = Model(1, created, demolished);
        var info = Info(View(Middle, FilterId), Filter(Presentation(filter)), element);

        Assert.Equal(leftOut, ViewPhaseVisibility.LeftOut(info, ViewId).Contains(element.Id));
    }

    [Theory]
    [InlineData("no stored phase")]
    [InlineData("no stored filter")]
    [InlineData("filter None")]
    [InlineData("filter table not decoded")]
    [InlineData("no phase order")]
    public void NothingIsLeftOutByPhaseWithoutTheViewsOwnEvidence(string missing)
    {
        var view = View(missing == "no stored phase" ? null : Middle,
            missing == "no stored filter" ? null : missing == "filter None" ? -1 : FilterId);
        // The reader gives a view without a stored phase the model's most common one; that guess must not filter.
        if (missing == "no stored phase") Add(view, BuiltInParameter.VIEW_PHASE, StorageType.ElementId, Middle);
        var info = Info(view, Filter(missing == "filter table not decoded" ? null : Presentation("Show Complete")),
            Model(1, Last, -1), Model(2, First, Middle));
        if (missing == "no phase order") info.SerializedProjectPhaseIds = null;

        Assert.Empty(ViewPhaseVisibility.LeftOut(info, ViewId));
    }

    [Theory]
    [InlineData(FilterId)]
    // No filter ("None") shows every status, but a room still belongs to its own phase alone.
    [InlineData(-1)]
    public void ARoomIsDrawnOnlyInItsOwnPhase(int filter)
    {
        var here = new Element { Id = 1, CategoryId = (int)BuiltInCategory.OST_Rooms, SerializedRoomPhaseId = Middle };
        var earlier = new Element { Id = 2, CategoryId = (int)BuiltInCategory.OST_Rooms, SerializedRoomPhaseId = First };
        var info = Info(View(Middle, filter), Filter(Presentation("Show All")), here, earlier);

        Assert.Equal([2], ViewPhaseVisibility.LeftOut(info, ViewId));
    }

    // A stair's or railing's part stores no phase of its own (absent or the null id) and goes with the owner that does.
    // A baluster reaches its railing through the railing's baluster symbol. Without a view the same holds.
    [Theory]
    [InlineData(null, true)]
    [InlineData(-1, true)]
    [InlineData(-1, false)]
    public void AStairOrRailingPartFollowsItsOwnersPhase(int? ownPhase, bool inView)
    {
        // Built after the view's phase; without a view the last phase is drawn, so there the owners are demolished.
        Element Gone(int id) => inView ? Model(id, Last, -1) : Model(id, First, Middle);
        Element Part(int id, BuiltInCategory category, int owner) => new()
        {
            Id = id, CategoryId = (int)category, SerializedOwningElementId = owner, SerializedCreatedPhaseId = ownPhase,
        };
        var elements = new[]
        {
            Gone(1), Part(2, BuiltInCategory.OST_StairsRuns, 1), Part(3, BuiltInCategory.OST_StairsLandings, 1),
            Gone(4), Part(5, BuiltInCategory.OST_StairsRailingBaluster, 4),
            Part(6, BuiltInCategory.OST_StairsRailingBaluster, 5), Part(7, BuiltInCategory.OST_RailingTopRail, 4),
            Model(8, First, -1), Part(9, BuiltInCategory.OST_RailingTopRail, 8),
            // Another category is not decided by its owner, and a part owning itself ends the walk.
            Part(10, BuiltInCategory.OST_GenericModel, 1), Part(11, BuiltInCategory.OST_StairsRuns, 11),
            // A run with a phase of its own that does not know its stair is gone.
            RunBuiltWithTheFirstPhase(12, owner: 1),
            Phase(First), Phase(Middle), Phase(Last),
        };
        var info = inView ? Info([View(Middle, FilterId), Filter(Presentation("Show All")), .. elements]) : Info(elements);

        Assert.Equal([1, 2, 3, 4, 5, 6, 7, 12], ViewPhaseVisibility.LeftOut(info, inView ? ViewId : null).Order());

        static Element RunBuiltWithTheFirstPhase(int id, int owner)
        {
            var run = Model(id, First, -1);
            run.CategoryId = (int)BuiltInCategory.OST_StairsRuns;
            run.SerializedOwningElementId = owner;
            return run;
        }
    }

    [Theory]
    [InlineData(false, false, new[] { 3 })]
    // The view picks the second option of the set; the stored pair is read whichever way round it is.
    [InlineData(true, false, new[] { 2 })]
    [InlineData(true, true, new[] { 2 })]
    public void AnOptionsElementIsDrawnOnlyInTheOptionTheViewShows(bool viewPicksSecond, bool reversed, int[] leftOut)
    {
        var info = Info(View(null, null), OptionSet(50, primary: 51), Option(51, set: 50), Option(52, set: 50),
            InOption(1, -1), InOption(2, 51), InOption(3, 52));
        if (viewPicksSecond)
            info.ViewDesignOptionOverrides = new Dictionary<int, IReadOnlyList<(int, int)>>
            {
                [ViewId] = [reversed ? (52, 50) : (50, 52)],
            };

        Assert.Equal(leftOut, ViewPhaseVisibility.LeftOut(info, ViewId).Order());
    }

    [Fact]
    public void WithoutAViewTheLastPhaseAndThePrimaryOptionsAreDrawn()
    {
        var info = Info(OptionSet(50, primary: 51), Option(51, set: 50), Option(52, set: 50),
            Model(1, First, -1), Model(2, First, Middle), Model(3, Last, -1), InOption(4, 51), InOption(5, 52),
            Phase(First), Phase(Middle), Phase(Last));

        Assert.Equal([2, 5], ViewPhaseVisibility.LeftOut(info, null).Order());
    }

    [Fact]
    public void AViewHidesItsOwnHiddenElementsAndTheOnesItsPhaseLeavesOut()
    {
        var info = Info(View(Middle, FilterId), Filter(Presentation("Show Complete")),
            Model(1, First, -1), Model(2, First, Middle), Model(3, First, -1));
        info.ViewHiddenElements = new Dictionary<int, HashSet<int>> { [ViewId] = [3] };

        Assert.Equal([2, 3], ViewPhaseVisibility.HiddenInView(info, ViewId)!.Order());
        // The view's own saved set stays as stored.
        Assert.Equal([3], info.ViewHiddenElements[ViewId]);
        Assert.Null(ViewPhaseVisibility.HiddenInView(info, 1));
        // The check of one element answers as the combined set does.
        Assert.Equal([false, true, true], new[] { 1, 2, 3 }.Select(id => ViewPhaseVisibility.Hides(info, ViewId, id)));
        Assert.False(ViewPhaseVisibility.Hides(info, 1, 3));
    }

    // Hiding a stair or a railing takes its parts with it. A railing on a hidden stair is an element of its own.
    [Fact]
    public void AViewHidesThePartsOfAStairOrRailingItHides()
    {
        Element Part(int id, BuiltInCategory category, int owner) =>
            new() { Id = id, CategoryId = (int)category, SerializedOwningElementId = owner };
        var info = Info(Model(1, First, -1), Part(2, BuiltInCategory.OST_StairsRuns, 1),
            Part(3, BuiltInCategory.OST_StairsStringerCarriage, 1), Part(4, BuiltInCategory.OST_StairsRailing, 1),
            Part(5, BuiltInCategory.OST_RailingTopRail, 4), Part(6, BuiltInCategory.OST_GenericModel, 1),
            Model(7, First, -1), Part(8, BuiltInCategory.OST_StairsRailingBaluster, 7),
            Part(9, BuiltInCategory.OST_StairsRailingBaluster, 8));
        info.ViewHiddenElements = new Dictionary<int, HashSet<int>> { [ViewId] = [1, 7] };

        Assert.Equal([1, 2, 3, 7, 8, 9], ViewPhaseVisibility.HiddenInView(info, ViewId)!.Order());
        // The view's own saved set stays as stored.
        Assert.Equal([1, 7], info.ViewHiddenElements[ViewId].Order());
    }

    [Fact]
    public void AStairTheViewLeavesOutTakesItsPartsWithIt()
    {
        var stair = new Element { Id = 1, CategoryId = (int)BuiltInCategory.OST_Stairs, NativeHeaderDesignOptionId = 52 };
        var run = new Element { Id = 2, CategoryId = (int)BuiltInCategory.OST_StairsRuns, SerializedOwningElementId = 1 };
        var info = Info(View(null, null), OptionSet(50, primary: 51), Option(51, set: 50), Option(52, set: 50), stair, run);

        Assert.Equal([1, 2], ViewPhaseVisibility.LeftOut(info, ViewId).Order());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AViewWithoutAnalyticalModelsLeavesTheirElementsOut(bool excluded)
    {
        var info = Info(new Element { Id = 1, CategoryId = (int)BuiltInCategory.OST_BoundaryConditions },
            new Element { Id = 2, CategoryId = (int)BuiltInCategory.OST_PointLoads },
            new Element { Id = 3, CategoryId = (int)BuiltInCategory.OST_Walls });
        info.ViewsWithoutAnalyticalModels = excluded ? new HashSet<int> { ViewId } : new HashSet<int>();

        Assert.Equal(excluded ? new[] { 1, 2 } : [], ViewPhaseVisibility.LeftOut(info, ViewId).Order());
    }

    [SkippableFact]
    public void Read_StructuralSectionWithoutAnalyticalModelsLeavesItsSupportsOut()
    {
        const string file = "rst_basic_sample_project.rvt";
        var info = new RvtFileReader().Read(TestFiles.TryFindRelative(Path.Combine("2022", file)) ?? TestFiles.Find(file));
        const int wallSection = 1199134;

        Assert.Contains(wallSection, (IEnumerable<int>)info.ViewsWithoutAnalyticalModels!);
        var supports = info.Elements.Where(e => e.CategoryId == (int)BuiltInCategory.OST_BoundaryConditions).ToList();
        Assert.NotEmpty(supports);
        var leftOut = ViewPhaseVisibility.LeftOut(info, wallSection);
        Assert.All(supports, support => Assert.Contains(support.Id, (IEnumerable<int>)leftOut));
    }

    [Fact]
    public void PhaseFilterRecordKeepsItsPresentationTable()
    {
        byte[] name = System.Text.Encoding.Unicode.GetBytes("Show All");
        byte[] payload = [.. new byte[17 * sizeof(int) + 3], .. Words(8), .. name, 1, .. Words(7, 0, 0, 2, 2, 1, 2, 0)];

        Assert.Equal([0, 0, 2, 2, 1, 2, 0], ReadRecord(2955, payload)!.PhaseStatusPresentation);
    }

    private static RevitFileInfo Info(params Element[] elements) =>
        new() { Elements = elements.ToList(), SerializedProjectPhaseIds = [First, Middle, Last] };

    private static Element View(int? phase, int? filter)
    {
        var view = new Element { Id = ViewId, CategoryId = (int)BuiltInCategory.OST_Views, NativeStoredParameterIds = [] };
        Store(view, BuiltInParameter.VIEW_PHASE, phase);
        Store(view, BuiltInParameter.VIEW_PHASE_FILTER, filter);
        return view;

        static void Store(Element view, BuiltInParameter parameter, int? value)
        {
            if (value == null) return;
            Add(view, parameter, StorageType.ElementId, value);
            view.NativeStoredParameterIds = [.. view.NativeStoredParameterIds!, (int)parameter];
        }
    }

    private static void Add(Element element, BuiltInParameter id, StorageType storage, object value) =>
        element.Parameters.Add(BipHelpers.MakeBipParam((int)id, id.ToString(), storage, value));

    private static Element Phase(int id) => new() { Id = id, NativeRootClassName = "ProjectPhase" };

    private static Element Filter(int[]? presentation) =>
        new() { Id = FilterId, NativeRootClassName = "PhaseFilterElem", SerializedPhaseStatusPresentation = presentation };

    private static Element Model(int id, int created, int demolished) => new()
    {
        Id = id, CategoryId = (int)BuiltInCategory.OST_Walls,
        SerializedCreatedPhaseId = created, SerializedDemolishedPhaseId = demolished,
    };

    private static Element InOption(int id, int option) =>
        new() { Id = id, CategoryId = (int)BuiltInCategory.OST_Walls, NativeHeaderDesignOptionId = option };

    private static Element OptionSet(int id, int primary) => new() { Id = id, NativePrimaryDesignOptionId = primary };

    private static Element Option(int id, int set) => new() { Id = id, NativeDesignOptionSetId = set };

    private static TfBlockDeserializer.NativeParams? ReadRecord(ushort rootClass, byte[] payload)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        uint size = (uint)payload.Length + 2;
        writer.Write(100);
        writer.Write(0u);
        writer.Write(size);
        writer.Write(rootClass);
        writer.Write(payload);
        writer.Write(size);
        var block = stream.ToArray();
        return TfBlockDeserializer.ExtractParams(block, 0, size, rootClass);
    }

    private static byte[] Words(params long[] words) => words.SelectMany(w => BitConverter.GetBytes(unchecked((uint)w))).ToArray();
}
