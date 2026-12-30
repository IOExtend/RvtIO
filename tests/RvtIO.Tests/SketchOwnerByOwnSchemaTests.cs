using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>
/// Sketch owners of a file read by its own schema: the references of a record there are every id the record holds, so an
/// uncategorised element with an id table must not take the lines of a sketch whose lines name another owner.
/// </summary>
public class SketchOwnerByOwnSchemaTests
{
    private static Element Line(int id, int owner, double x0, double y0, double x1, double y1) => new()
    {
        Id = id, CategoryId = -2000045,
        References = [owner, id, owner],
        Location = new LocationCurve { CurveType = "Line", StartPoint = [x0, y0, 0], EndPoint = [x1, y1, 0] },
    };

    private static (RevitFileInfo Info, Element[] Lines, Element Junk) Model(ParsingState state)
    {
        Element[] square = [Line(11, 100, 0, 0, 1, 0), Line(12, 100, 1, 0, 1, 1), Line(13, 100, 1, 1, 0, 1), Line(14, 100, 0, 1, 0, 0)];
        Element[] other = [Line(21, 200, 5, 0, 7, 0), Line(22, 200, 7, 0, 7, 2), Line(23, 200, 7, 2, 5, 2), Line(24, 200, 5, 2, 5, 0)];
        var firstSketch = new Element { Id = 100, References = square.Select(e => e.Id).ToList() };
        var secondSketch = new Element { Id = 200, References = other.Select(e => e.Id).ToList() };
        // An id table that happens to hold the ids of eight lines: more lines than either sketch.
        var junk = new Element { Id = 50, References = square.Concat(other).Select(e => e.Id).ToList() };
        var info = new RevitFileInfo();
        Element[] lines = [.. square, .. other];
        info.Elements.AddRange(lines.Append(firstSketch).Append(secondSketch).Append(junk));
        foreach (var line in lines) state.SketchCurves[(uint)line.Id] = line.Location!;
        state.ScannedReferenceIds.Add((uint)junk.Id);
        return (info, lines, junk);
    }

    [Fact]
    public void LinesStayWithTheSketchTheirRecordNames_WhenAnUncategorisedElementHoldsTheirIds()
    {
        var state = new ParsingState { WideSchema = new FileSchema(new SchemaDocument()), R22View = true };
        var (info, lines, _) = Model(state);
        ElementBuilder.BuildSketchTopologyForTests(info, state);
        Assert.All(lines.Take(4), line => Assert.Equal(100, line.HostId));
        Assert.All(lines.Skip(4), line => Assert.Equal(200, line.HostId));
        Assert.Single(info.Elements.Single(e => e.Id == 100).SketchLoops!);
    }

    [Theory]
    [InlineData(true, true, 100, 200)]
    [InlineData(false, true, 50, 50)] // its parent lists begin where the earlier reader expected them: the group keeps the lines
    [InlineData(true, false, 50, 50)] // read in the Revit 2022 layout
    public void LinesOfAGroupBelongToTheSketchThatListsThem(bool behindDoubles, bool ownSchema, int first, int second)
    {
        var state = ownSchema ? new ParsingState { WideSchema = new FileSchema(new SchemaDocument()), R22View = true } : new ParsingState();
        var (info, lines, group) = Model(state);
        state.ScannedReferenceIds.Clear();
        (group.NativeRootClassName, group.ReferencesBehindDoubles) = ("ElementGroup", behindDoubles);
        state.ElemClassIdx[100] = state.ElemClassIdx[200] = 4065;
        ElementBuilder.BuildSketchTopologyForTests(info, state);
        Assert.All(lines.Take(4), line => Assert.Equal(first, line.HostId));
        Assert.All(lines.Skip(4), line => Assert.Equal(second, line.HostId));
    }

    [Fact]
    public void AFloorKeepsTheLinesItListsEvenWhenTheirRecordsNameAnotherCandidate()
    {
        var state = new ParsingState { WideSchema = new FileSchema(new SchemaDocument()), R22View = true };
        var (info, lines, junk) = Model(state);
        junk.CategoryId = -2000032;
        ElementBuilder.BuildSketchTopologyForTests(info, state);
        Assert.All(lines, line => Assert.Equal(junk.Id, line.HostId));
    }

    /// <summary>A family that lists a sketch and its two lines is their host where the scan took the sketch for a curve as well.</summary>
    [Theory]
    [InlineData(4065, false, 100)]
    [InlineData(4065, true, null)]  // a curve with a line style is no sketch line
    [InlineData(2050, false, null)] // a graphic style is no sketch
    public void TwoLinesOfASketchBelongToTheFamilyThatListsBoth(int otherClass, bool styled, int? expected)
    {
        var state = new ParsingState { WideSchema = new FileSchema(new SchemaDocument()), R22View = true };
        Element[] lines = [Line(11, 0, 0, 0, 1, 0), Line(12, 0, 1, 0, 1, 1)];
        foreach (var line in lines) (state.SketchCurves[(uint)line.Id], line.References) = (line.Location!, null);
        state.SketchCurves[20] = lines[0].Location!;
        state.NativeRootClassNames[20] = "other";
        state.ElemClassIdx[20] = (ushort)otherClass;
        if (styled) state.DetailCurveStyles[20] = 5;
        var info = new RevitFileInfo();
        info.Elements.AddRange([.. lines, new Element { Id = 20 }, new Element { Id = 100, References = [11, 12, 20] }]);

        ElementBuilder.DropCurvesOfOtherClasses(state);
        ElementBuilder.BuildSketchTopologyForTests(info, state);

        Assert.All(lines, line => Assert.Equal(expected, line.HostId));
    }

    [Fact]
    public void ARecordWhoseParentListsWereWalkedKeepsItsReferences()
    {
        var state = new ParsingState { WideSchema = new FileSchema(new SchemaDocument()), R22View = true };
        var (info, lines, junk) = Model(state);
        state.ScannedReferenceIds.Clear();
        ElementBuilder.BuildSketchTopologyForTests(info, state);
        Assert.All(lines, line => Assert.Equal(junk.Id, line.HostId));
    }

    [Fact]
    public void ARecordOfTheEarlierLayoutKeepsTheBroadestOwner()
    {
        var state = new ParsingState();
        var (info, lines, junk) = Model(state);
        ElementBuilder.BuildSketchTopologyForTests(info, state);
        Assert.All(lines, line => Assert.Equal(junk.Id, line.HostId));
    }
}
