using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

public class MitredMullionAxisTests
{
    private static readonly string[] Classes = ["MullionSymFamRef", "GLine", "MullionTrimNeighbor", "CurveLoop"];

    // The axis of 12 runs down Z; the one trim is a path of one line at 45 degrees to it.
    private static double? Read(int flags = 3, double pathX = 0.6, double pathZ = -0.8, bool trimmed = true, bool exact = true, int curves = 1,
        int secondPath = 0, double start = 0, double end = 12)
    {
        var walk = new WideBlockWalker.Walk { Exact = exact, QueueLinks = [] };
        void Queue(string name, int parent, string field)
        {
            walk.Queue.Add(Array.IndexOf(Classes, name));
            walk.QueueLinks.Add(new(parent, field, 0));
        }
        void Add(int queue, string key, WideBlockWalker.CaptureKind kind, long integer = 0, double real = 0, int? target = null) =>
            walk.Captures.Add(new(key, kind, integer, real, null, queue < 0, queue, "", key[(key.IndexOf('.') + 1)..], TargetQueueIndex: target));
        void Reals(int queue, string key, params double[] values)
        {
            foreach (double value in values) Add(queue, key, WideBlockWalker.CaptureKind.Real, real: value);
        }

        Add(-1, "FamilySymbol.m_refs@0", WideBlockWalker.CaptureKind.PointerClass, 1, target: 0);
        Queue("MullionSymFamRef", -1, "m_refs");
        Add(0, "MullionSymFamRef.m_trimEnd0", WideBlockWalker.CaptureKind.PointerClass, 0);
        Add(0, "MullionSymFamRef.m_trimEnd1", WideBlockWalker.CaptureKind.PointerClass, trimmed ? 2 : 0);
        Queue("GLine", 0, "m_pCurve");
        Reals(1, "GCurve.m_endParams", start, end);
        Reals(1, "GLine.m_dirVec", 0, 0, -1);
        if (trimmed)
        {
            Queue("MullionTrimNeighbor", 0, "m_trimEnd1");
            Add(2, "MullionTrimNeighbor.m_flags", WideBlockWalker.CaptureKind.Integer, flags);
            Add(2, "MullionTrimNeighbor.m_trimPath2", WideBlockWalker.CaptureKind.PointerClass, secondPath);
            Queue("CurveLoop", 2, "m_trimPath");
            Add(3, "CurveLoop.m_curves#", WideBlockWalker.CaptureKind.Integer, curves);
            Queue("GLine", 3, "m_curves");
            Reals(4, "GLine.m_dirVec", pathX, 0, pathZ);
        }
        return RebarReader.MitredMullionAxis(id => Classes[id], walk);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void MitredMullionKeepsItsAxisLength(int flags) => Assert.Equal(12, Read(flags));

    [Theory]
    [InlineData(0, 1e30)]
    [InlineData(-1e30, 12)]
    [InlineData(double.NaN, 12)]
    public void MitredMullionNeedsTwoSetAxisBounds(double start, double end) => Assert.Null(Read(start: start, end: end));

    [Theory]
    [InlineData(6, 0.6, -0.8)] // other flags
    [InlineData(3, 1, 0)] // a square trim
    [InlineData(3, 0, -1)] // a trim along the axis
    public void OtherTrimsGiveNoLength(int flags, double pathX, double pathZ) => Assert.Null(Read(flags, pathX, pathZ));

    [Fact]
    public void UntrimmedOrPartlyReadTypeGivesNoLength()
    {
        Assert.Null(Read(trimmed: false));
        Assert.Null(Read(exact: false));
        Assert.Null(Read(curves: 2));
        Assert.Null(Read(secondPath: 1));
    }
}
