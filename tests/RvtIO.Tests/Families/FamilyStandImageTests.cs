using RvtIO.BuiltIns;
using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>An instance off the axis of the revolution it stands on, with a plane aligned to a line that a label turns about its
/// start: the one shape of it that is read, and every way it may differ, which is refused.</summary>
public class FamilyStandImageTests
{
    private const int Revolution = 50, Instance = 60, Symbol = 61, Cap = 7, OtherCap = 8, Line = 90, Sketch = 91;
    private const long Angle = 110, Label = 120;

    // Revolution: axis Z, sketch plane Y = 0, profile on +X; the turn runs down from a quarter turn to none; the instance is in the
    // sketch plane at x = 0.5, z = 1 and stands on the end cap, its plane 3 through the axis, where the line runs along Y. Plane 1 is across X, plane 3 across Y.
    private static FamilyRecords Imaged(Func<FamilyRecords, FamilyRecords>? change = null)
    {
        var records = SyntheticRevolution.Cylinder();
        records = records with
        {
            Revolutions = [SyntheticRevolution.Turn() with { StartAngle = Math.PI / 2, EndAngle = 0, CapFaces = new Dictionary<int, int> { [Cap] = 1, [OtherCap] = 2 } }],
            Associations = [new(Revolution, (long)BuiltInParameter.REVOLUTION_END_ANGLE, Angle)],
            Symbols = [new FamilySymbolRecord(Symbol, 999, [], new Dictionary<int, FamilyLocalPlane> { [3] = new([-0.5, 0, 0], [1, 0, 0]) })],
            Instances = [new FamilyInstanceRecord(Instance, Symbol, Symbol, [0.5, 0, 1], [[1, 0, 0], [0, 1, 0], [0, 0, 1]], Revolution,
                new(Revolution, OtherCap, -1), [0, 1, 0], Shown: true)],
            Lines = [.. records.Lines, new FamilySketchLine(Line, Sketch, true, [0, 0, 0], [0, 1, 0])],
            SketchPlanes = new Dictionary<int, FamilySketchPlane> { [Sketch] = new([0, 0, 1], null) },
            Dimensions =
            [
                .. records.Dimensions,
                SyntheticFamily.Alignment(300, 0, (Instance, 3, -1), (Line, 0, -1)),
                SyntheticFamily.Alignment(301, 0, (Line, 0, 0), (1, 0, -1)),
                SyntheticFamily.Alignment(302, 1, (Line, 0, 0), (3, 0, -1)),
            ],
            AngularDimensions = [new FamilyAngularDimension(400, [new(Line, 0, -1), new(1, 0, -1)], Label, 0, 0, FamilyRules.LockedSegmentFlag, false)
                { Sector = SectorTo(1, 1) }],
        };
        return change == null ? records : change(records);
    }

    // The angle drawn about the start of the line, its point on the given sides along the line (y) and across the plane (x).
    private static AngleSector SectorTo(int along, int across) => new([0.3 * across, 0.4 * along, 0], [0, 0, 0], 0.5, [0, 0, 1]);

    [Fact]
    public void AnInstanceAlignedToALineThatALabelTurnsIsRead()
    {
        var (model, refusal) = FamilyModelBuilder.Build(Imaged());
        Assert.Null(refusal);
        var turn = Assert.Single(model!.Placements).Turn!;
        Assert.Equal(3, turn.ImageTag);
        Assert.Equal(Label, turn.LineParameterId);
    }

    [Theory]
    [InlineData(0, 0, false)]
    [InlineData(0, 1, true)]
    [InlineData(99, -1, false)]
    public void AnAngularWitnessMustNameTheWholeLine(int tag, int subTag, bool reversed)
    {
        var records = Imaged();
        FamilyReference line = new(Line, tag, subTag), plane = new(1, 0, -1);
        records = records with
        {
            AngularDimensions = [records.AngularDimensions![0] with { References = reversed ? [plane, line] : [line, plane] }],
        };

        var (model, refusal) = FamilyModelBuilder.Build(records);

        Assert.Null(model);
        Assert.Equal(new RvtFamilyRefusal("unsupported-construct", "measure of 300 to instance 60 that turns"), refusal);
    }

    public static TheoryData<string> Variants => new()
    {
        "unlocked-alignment", "line-off-plane", "label-saved-nonzero", "label-unlabelled", "label-to-wrong-plane", "start-not-held-across",
        "start-held-twice-across", "constraint-on-line", "second-angle", "referrer-on-line", "instance-named-twice", "sketch-normal-wrong",
        "other-alignment-to-line", "line-reversed", "line-slanted", "label-driven",
        "sector-unknown", "sector-across", "sector-elsewhere", "sector-on-the-plane",
    };

    // A work plane that follows the line, upright through it, with what stands on it: nothing, a form or an instance, or one
    // of those on such a plane that follows the sketch of the line.
    private static FamilyRecords OnAWorkPlane(string what)
    {
        const int WorkPlane = 95, ProfileSketch = 96, Form = 97, Second = 98;
        var records = Imaged();
        records = records with { Referrers = [.. records.Referrers, new(WorkPlane, "SketchPlane", "GeomRef.m_elemId", Line)] };
        FamilyReference host = new(what.EndsWith("-on-the-sketch", StringComparison.Ordinal) ? Sketch : Line, 0, -1);
        return what switch
        {
            "nothing" => records,
            "form" or "form-on-the-sketch" => records with
            {
                Lines =
                [
                    .. records.Lines,
                    new(131, ProfileSketch, true, [0, 0, 0], [0, 1, 0]), new(132, ProfileSketch, true, [0, 1, 0], [0, 1, 1]),
                    new(133, ProfileSketch, true, [0, 1, 1], [0, 0, 1]), new(134, ProfileSketch, true, [0, 0, 1], [0, 0, 0]),
                ],
                Joints = [.. records.Joints, new(131, 1, 132, 0), new(132, 1, 133, 0), new(133, 1, 134, 0), new(134, 1, 131, 0)],
                Extrusions =
                [
                    new FamilyExtrusionRecord(Form, ProfileSketch, 0, 1, [0, 0, 0], [1, 0, 0], host, [[0, 1, 2, 3]],
                        new Dictionary<int, FamilyProfileCurve> { [0] = new(131, false), [1] = new(132, false), [2] = new(133, false), [3] = new(134, false) },
                        new Dictionary<int, int[]>(), new Dictionary<int, int[]>(), new Dictionary<int, int>()),
                ],
            },
            _ => records with
            {
                Instances =
                [
                    .. records.Instances!,
                    new FamilyInstanceRecord(Second, Symbol, Symbol, [0, 0.5, 0.5], [[1, 0, 0], [0, 1, 0], [0, 0, 1]], WorkPlane,
                        host, [1, 0, 0], Shown: true),
                ],
            },
        };
    }

    // The label turns the line, and a work plane that follows it turns too, which what stands on it would have to follow.
    [Theory]
    [InlineData("form")]
    [InlineData("instance")]
    [InlineData("form-on-the-sketch")]
    [InlineData("instance-on-the-sketch")]
    public void WhatStandsOnAWorkPlaneOfTheTurnedLineIsRefused(string what)
    {
        var (model, refusal) = FamilyModelBuilder.Build(OnAWorkPlane(what));

        Assert.Null(model);
        Assert.Equal(new RvtFamilyRefusal("unsupported-construct", "measure of 300 to instance 60 that turns"), refusal);
    }

    [Fact]
    public void AWorkPlaneOfTheTurnedLineThatNothingStandsOnIsRead()
    {
        var (model, refusal) = FamilyModelBuilder.Build(OnAWorkPlane("nothing"));

        Assert.Null(refusal);
        Assert.Equal(Label, Assert.Single(model!.Placements).Turn!.LineParameterId);
    }

    [Theory]
    [InlineData(1, false, false)] // The line alone records the join at its moving end.
    [InlineData(1, true, false)] // The profile alone records the same join.
    [InlineData(0, false, true)] // A join at the fixed pivot does not have to turn.
    public void AJoinToAnIndependentProfileMayNotDependOnTheMovingEnd(int end, bool incoming, bool supported)
    {
        const int ProfileLine = 131;
        var records = OnAWorkPlane("form");
        var extrusion = Assert.Single(records.Extrusions);
        records = records with
        {
            Extrusions = [extrusion with { PlaneHost = null }],
            Referrers = Imaged().Referrers,
        };
        Assert.Null(FamilyModelBuilder.Build(records).Refusal);

        FamilySketchJoint joint = incoming ? new(ProfileLine, end, Line, end) : new(Line, end, ProfileLine, end);
        var (model, refusal) = FamilyModelBuilder.Build(records with { Joints = [.. records.Joints, joint] });
        if (supported)
        {
            Assert.Null(refusal);
            Assert.Equal(Label, Assert.Single(model!.Placements).Turn!.LineParameterId);
        }
        else
        {
            Assert.Null(model);
            Assert.Equal(new RvtFamilyRefusal("unsupported-construct", "measure of 300 to instance 60 that turns"), refusal);
        }
    }

    // A line drawn the other way from its start, the angle in the sector beside it: the label turns it the same way about.
    [Fact]
    public void ALineDrawnTheOtherWayIsReadWithItsOwnSector()
    {
        var records = Vary("line-reversed", Imaged());
        records = records with { AngularDimensions = [records.AngularDimensions![0] with { Sector = SectorTo(-1, -1) }] };

        var (model, refusal) = FamilyModelBuilder.Build(records);

        Assert.Null(refusal);
        Assert.Equal(3, Assert.Single(model!.Placements).Turn!.ImageTag);
    }

    private static FamilyRecords Vary(string name, FamilyRecords r)
    {
        FamilyDimensionRecord Dim(int id) => r.Dimensions.Single(d => d.Id == id);
        FamilyRecords Without(int id) => r with { Dimensions = [.. r.Dimensions.Where(d => d.Id != id)] };
        FamilyRecords Replace(FamilyDimensionRecord d) => r with { Dimensions = [.. r.Dimensions.Select(x => x.Id == d.Id ? d : x)] };
        switch (name)
        {
            case "unlocked-alignment": return Replace(Dim(300) with { SegmentFlags = [0] });
            case "line-off-plane": return r with { Lines = [.. r.Lines.Select(l => l.Id == Line ? l with { Start = [0.2, 0, 0], End = [0.2, 1, 0] } : l)] };
            case "label-saved-nonzero": return r with { AngularDimensions = [r.AngularDimensions![0] with { Value = 0.3 }] };
            case "label-unlabelled": return r with { AngularDimensions = [r.AngularDimensions![0] with { ParameterId = -1 }] };
            case "label-to-wrong-plane": return r with { AngularDimensions = [r.AngularDimensions![0] with { References = [new(Line, 0, -1), new(3, 0, -1)] }] };
            case "start-not-held-across": return Without(301);
            case "start-held-twice-across": return Replace(Dim(302) with { References = [new(Line, 0, 0), new(1, 0, -1)] });
            case "constraint-on-line": return r with { Constraints = [.. r.Constraints, new(Sketch, "VarSketchHorVerConstrObj", Line)] };
            case "second-angle": return r with { AngularDimensions = [.. r.AngularDimensions!, new FamilyAngularDimension(401, [new(Line, 0, -1), new(3, 0, -1)], 121, 0, 0, FamilyRules.LockedSegmentFlag, false)] };
            case "referrer-on-line": return r with { Referrers = [.. r.Referrers, new(777, "Foo", "Foo.m_line", Line)] };
            case "instance-named-twice": return r with { Dimensions = [.. r.Dimensions, SyntheticFamily.Alignment(303, 0, (Instance, 3, -1), (1, 0, -1))] };
            case "sketch-normal-wrong": return r with { SketchPlanes = new Dictionary<int, FamilySketchPlane> { [Sketch] = new([1, 0, 0], null) } };
            case "other-alignment-to-line": return r with { Planes = [.. r.Planes, new FamilyPlaneRecord(8, "RefPlane", 12, [0, 0, 0], [1, 0, 0])], Dimensions = [.. r.Dimensions, SyntheticFamily.Alignment(303, 0, (Line, 0, -1), (8, 0, -1))] };
            case "line-reversed": return r with { Lines = [.. r.Lines.Select(l => l.Id == Line ? l with { End = [0, -1, 0] } : l)] };
            case "line-slanted": return r with { Lines = [.. r.Lines.Select(l => l.Id == Line ? l with { End = [0.1, 1, 0] } : l)] };
            case "label-driven": return r with { AngularDimensions = [r.AngularDimensions![0] with { Driven = true }] };
        }
        AngleSector sector = r.AngularDimensions![0].Sector!;
        return r with
        {
            AngularDimensions = [r.AngularDimensions[0] with
            {
                Sector = name switch
                {
                    "sector-unknown" => null,
                    // The label turns the line to the other side of the plane, against the cap.
                    "sector-across" => SectorTo(1, -1),
                    "sector-elsewhere" => sector with { Centre = [0.4, 0, 0], Origin = [0.7, 0.4, 0] },
                    "sector-on-the-plane" => sector with { Origin = [0, 0.5, 0] },
                    _ => throw new ArgumentException(name),
                },
            }],
        };
    }

    [Theory]
    [MemberData(nameof(Variants))]
    public void AnyOtherShapeOfItIsRefused(string name)
    {
        var (model, refusal) = FamilyModelBuilder.Build(Imaged(r => Vary(name, r)));

        Assert.Null(model);
        Assert.Equal("measure of 300 to instance 60 that turns", refusal!.Detail);
    }
}
