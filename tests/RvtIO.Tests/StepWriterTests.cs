using RvtIO.Ifc;
using Xunit;

namespace RvtIO.Tests;

public class StepWriterTests
{
    [Theory]
    [InlineData(-1e-12, "-1.0E-12")]
    [InlineData(1e20, "1.0E+20")]
    [InlineData(1.25e-12, "1.25E-12")]
    [InlineData(2, "2.")]
    [InlineData(2.5, "2.5")]
    public void Real_PutsDecimalPointInExponentMantissa(double value, string expected)
    {
        Assert.Equal(expected, StepWriter.Real(value));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void RefList_ResolvesEveryOccurrenceInOrderAndMatchesStepList(int count)
    {
        int[] ids = [int.MaxValue, 1, int.MaxValue, 10, 999];
        var points = ids.Take(count).ToList();
        var visited = new List<int>();

        string actual = StepWriter.RefList(points, point =>
        {
            visited.Add(point);
            return point;
        });

        Assert.Equal(points, visited);
        Assert.Equal(StepWriter.List(points.Select(StepWriter.Ref)), actual);
    }

    [Fact]
    public void Rollback_ForgetsTheArcsOfThePolylinesItTakesBack()
    {
        var w = new StepWriter();
        int kept = w.Add("IFCPOLYLINE", "()");
        w.PolylineArcs[kept] = [new(0, 1, 0.1)];
        var checkpoint = w.CreateCheckpoint();
        int takenBack = w.Add("IFCPOLYLINE", "()");
        w.PolylineArcs[takenBack] = [new(0, 2, 0.3)];

        w.Rollback(checkpoint);

        // the id is given out again, to a polyline whose writer knows of no arc
        Assert.Equal(takenBack, w.Add("IFCPOLYLINE", "()"));
        Assert.Equal([kept], w.PolylineArcs.Keys);
    }

    [Fact]
    public void KeepsTheTextOfEveryEntityThroughRollbacksAndReplacements()
    {
        var w = new StepWriter();
        int first = w.Add("IFCCARTESIANPOINT", "(0.,0.,0.)");
        int named = w.Add("IFCWALL", "'2O2Fr$t4X7Zf8NOew3FLOH',#1,'Стена \\X2\\0410\\X0\\',$,$,$");
        var checkpoint = w.CreateCheckpoint();
        w.Add("IFCDIRECTION", "(1.,0.,0.)");
        // an entity written before the checkpoint changes after it: a rollback keeps its new text
        w.ReplaceArgs(0, "(1.,2.,3.)");
        w.Add("IFCDIRECTION", "(0.,1.,0.)");
        // a shorter text takes the place of the old one
        w.ReplaceEntity(1, "IFCWALL", "'2O2Fr$t4X7Zf8NOew3FLOH',#1,'Стена \\X2\\0410\\X0\\',$");
        w.Rollback(checkpoint);
        string large = "(" + string.Join(",", Enumerable.Range(1, 200_000).Select(id => $"#{id}")) + ")";
        int relation = w.Add("IFCRELAGGREGATES", large);
        int after = w.Add("IFCDIRECTION", "(0.,0.,1.)");

        Assert.Equal(4, w.EntityCount);
        Assert.Equal((first, "IFCCARTESIANPOINT", "(1.,2.,3.)"), w.EntityAt(0));
        Assert.Equal((named, "IFCWALL", "'2O2Fr$t4X7Zf8NOew3FLOH',#1,'Стена \\X2\\0410\\X0\\',$"), w.EntityAt(1));
        Assert.Equal((relation, "IFCRELAGGREGATES", large), w.EntityAt(2));
        Assert.Equal((after, "IFCDIRECTION", "(0.,0.,1.)"), w.EntityAt(3));
        Assert.Equal("2O2Fr$t4X7Zf8NOew3FLOH", w.LeadingStringAt(1));
        Assert.Null(w.LeadingStringAt(0));
        Assert.True(w.ArgsStartWithQuote(1));
        Assert.False(w.ArgsStartWithQuote(2));
        Assert.Equal([1], w.ReferencesAt(1));
        Assert.Equal(Enumerable.Range(1, 200_000), w.ReferencesAt(2));

        var text = new StringWriter { NewLine = "\n" };
        w.WriteTo(text, "f", "IFC2X3", "d", "a", timestamp: DateTimeOffset.UnixEpoch);
        string[] data = text.ToString().Split('\n').SkipWhile(line => line != "DATA;").Skip(1).Take(4).ToArray();
        Assert.Equal($"#{first}=IFCCARTESIANPOINT((1.,2.,3.));", data[0]);
        Assert.Equal($"#{named}=IFCWALL('2O2Fr$t4X7Zf8NOew3FLOH',#1,'Стена \\X2\\0410\\X0\\',$);", data[1]);
        Assert.Equal($"#{relation}=IFCRELAGGREGATES({large});", data[2]);
        Assert.Equal($"#{after}=IFCDIRECTION((0.,0.,1.));", data[3]);
    }
}
