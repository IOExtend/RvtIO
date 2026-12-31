using RvtIO.BuiltIns;
using RvtIO.Families;
using RvtIO.Meshes;
using Xunit;
using static RvtIO.Tests.Families.SyntheticSweep;

namespace RvtIO.Tests.Families;

/// <summary>A sweep whose profile reaches the middle of its ring, one whose path is drawn in a sketch of its own, an arc of its
/// profile held at one end by a tangent, and the model group that holds a form with its sketch.</summary>
public class FamilyGroupedSweepTests
{
    private const int Group = 900;

    // The frame of SyntheticSweep as the file has it when the profile reaches the middle of the opening: 0.4 wide, the profile
    // 0.1 outside the path and 0.2 inside it.
    internal static FamilyRecords Touching()
    {
        var frame = Frame();
        double[] Path(double[] point) => [point[0] * 0.2, point[1], point[2]];
        double[] Profile(double[] point) => [point[0] + 0.8, point[1], point[2]];
        return frame with
        {
            Planes = [.. frame.Planes.Select(plane => plane.ElementId is 2 or 3 ? plane with { Origin = Path(plane.Origin) } : plane)],
            Lines = [.. frame.Lines.Select(line => line.SketchId == 60
                ? line with { Start = Path(line.Start), End = Path(line.End) }
                : line.SketchId == 70 ? line with { Start = Profile(line.Start), End = Profile(line.End) } : line)],
            Dimensions = [.. frame.Dimensions.Select(dimension => dimension.Id == 21 ? dimension with { SegmentValues = [0.4] } : dimension)],
            Sweeps = [frame.Sweeps![0] with
            {
                ProfileOrigin = Profile(frame.Sweeps![0].ProfileOrigin),
                ProfilePlanes = [.. frame.Sweeps![0].ProfilePlanes.Select(plane => plane with { Origin = Profile(plane.Origin) })],
            }],
        };
    }

    // The profile of a ring that runs to where the legs meet has no hole: its mitred legs touch along the middle of the opening
    // and make four pieces squeezed to a line, which are no part of the solid.
    [Fact]
    public void AProfileThatRunsToTheMiddleOfItsRingTouchesItselfWhereTheFileHasItSo()
    {
        var faces = Faces(Touching(), (Width, 0.4), (Height, 2), (Depth, 0.2));

        Assert.Equal(0.3 * 0.25 * (2 * 0.4 + 2 * 2 - 8 * 0.05), Volume(faces), 1e-9);
        Assert.Null(Compute(Touching(), (Width, 0.4), (Height, 2), (Depth, 0.2)).Refusal);
        // Short of the middle the legs do not meet at all.
        Assert.Null(Compute(Touching(), (Width, 0.5), (Height, 2), (Depth, 0.2)).Refusal);
    }

    // The mitred legs of that profile make pieces squeezed to a line: a side of no length is no side, and what is left is the solid.
    [Fact]
    public void ThePiecesOfARingSqueezedToALineHaveNoSides()
    {
        var model = Built(Touching());
        var values = new Dictionary<long, double> { [Width] = 0.4, [Height] = 2, [Depth] = 0.2 };

        var faces = FamilySweepBuilder.Faces(Assert.Single(model.Sweeps), FamilySolver.Solve(model, values).Positions!, 0);

        Assert.Equal(0.3 * 0.25 * (2 * 0.4 + 2 * 2 - 8 * 0.05), Volume(faces), 1e-9);
    }

    [Theory]
    // The legs overlap.
    [InlineData(0.4, 0.25)]
    [InlineData(0.3, 0.2)]
    public void ALegThatOverlapsTheOneAcrossTheOpeningIsRefusedWhereverTheFileHasThemTouch(double width, double depth) =>
        Assert.Equal("degenerate-geometry", Compute(Touching(), (Width, width), (Height, 2), (Depth, depth)).Refusal?.Code);

    // Boxes that only touch are no overlap, but the file has to show them touching as well: a type that brings the legs together
    // where the file keeps them apart is refused.
    [Fact]
    public void ALegThatOnlyTouchesTheOneAcrossTheOpeningIsRefusedWhereTheFileHasThemApart() =>
        Assert.Equal("degenerate-geometry", Compute(Frame(), (Width, 0.6), (Height, 4), (Depth, 0.3)).Refusal?.Code);

    // The path in a sketch of its own, as the 3D path of a sweep is kept: a record of the path names the sweep and its lines, which
    // name the path and one another.
    private static FamilyRecords Drawn()
    {
        var records = Pi();
        return records with
        {
            Referrers =
            [
                .. records.Referrers.Where(referrer => referrer.ClassName != "VarSketch"),
                new(60, "Path3d", "SketchBase.m_userId", Sweep),
                .. new[] { 61, 62, 63 }.Select(line => new FamilyReferrer(60, "Path3d", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", line)),
                .. new[] { 61, 62, 63 }.Select(line => new FamilyReferrer(line, "CurveElem", "Path3dMembership.GroupMembership.m_groupId", 60)),
                new(62, "CurveElem", "EdgeRefCurveData.GeomRef.m_elemId", 61),
                new(80, "ProfileRefPlane", "Path3dMembership.GroupMembership.m_groupId", 60),
            ],
        };
    }

    [Fact]
    public void ThePathOfASweepDrawnInASketchOfItsOwnIsRead()
    {
        var faces = Faces(Drawn(), (Width, 3), (Height, 4), (Depth, 0.3));

        Assert.Equal(Volume(Faces(Pi(), (Width, 3), (Height, 4), (Depth, 0.3))), Volume(faces), 1e-9);
    }

    [Fact]
    public void AnythingElseThatNamesALineOfADrawnPathIsNotRead()
    {
        // A line of the sketch that is no line of the path, a line of another sketch, and a join to a line outside the path.
        var records = Drawn();
        AssertRefused(records.Add(new FamilyReferrer(60, "Path3d", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", 71)),
            "unrecognized-reference", "Path3d 60");
        AssertRefused(records.Add(new FamilyReferrer(71, "CurveElem", "Path3dMembership.GroupMembership.m_groupId", 60)),
            "unrecognized-reference", "CurveElem 71");
        AssertRefused(records.Add(new FamilyReferrer(62, "CurveElem", "EdgeRefCurveData.GeomRef.m_elemId", 71)),
            "unrecognized-reference", "CurveElem 62");
        // A line of the path picked from one that it does not meet is placed by that line.
        AssertRefused(records.Add(new FamilyReferrer(63, "CurveElem", "EdgeRefCurveData.GeomRef.m_elemId", 61)),
            "unrecognized-reference", "CurveElem 63");
    }

    // A coordinate of the drawn path that no relation places stays where the file draws it, as a loose coordinate of a profile does.
    [Fact]
    public void ACoordinateOfADrawnPathThatNothingPlacesStaysWhereTheFileDrawsIt()
    {
        var records = Drawn().Without(32);

        var faces = Faces(records, (Width, 3), (Height, 4), (Depth, 0.2));

        // The top of the path is the height it is drawn at, 2, not the 4 the label gives the plane.
        Assert.Equal(0.3 * 0.25 * (2 * 2 + 3 - 4 * 0.05), Volume(faces), 1e-9);
    }

    // The profile of Rounded with its arc held at the start by a tangent to the side it ends, which the sketch keeps vertical, and its
    // other end on the top, which the sketch keeps horizontal, as the end that nothing else places.
    private static FamilyRecords TangentHeld(bool keepsTop = true)
    {
        var records = Rounded(heldEnds: 0).Without(88);
        return records with
        {
            Constraints =
            [
                .. records.Constraints.Where(constraint => constraint.ClassName != "VarSketchArcEndAngleConstrObj"),
                new(70, "VarSketchTangentJoinConstrObj", Tangent: new(75, 0, 72, 1)),
                new(70, "VarSketchHorVerConstrObj", CurveId: 72),
                .. keepsTop ? [new FamilySketchConstraint(70, "VarSketchHorVerConstrObj", CurveId: 73)] : Array.Empty<FamilySketchConstraint>(),
            ],
        };
    }

    [Fact]
    public void AnArcOfTheProfileHeldAtOneEndByATangentFollowsTheLineThatHoldsItsOtherEnd()
    {
        var model = Built(TangentHeld());
        var solution = FamilySolver.Solve(model, new Dictionary<long, double> { [Width] = 3, [Height] = 4, [Depth] = 0.3 });

        Assert.Null(solution.Refusal);
        Assert.Single(model.Sweeps);
    }

    [Fact]
    public void AnEndThatNoLineKeptAlongAnAxisHoldsIsNotFollowed()
    {
        // The line the free end is on is not kept along an axis, so nothing says where the circle meets it.
        AssertRefused(TangentHeld(keepsTop: false), "unsupported-construct", "curve 75");
    }

    // A blend and its two sketches in a model group, which a family keeps to place a form once more. Only the right side of the
    // bottom is placed (by a plane the width moves): the left side and the sides of the top are placed by nothing.
    private static FamilyRecords Grouped()
    {
        var records = SyntheticFamily.Blend().Without(33).Without(71).Without(73);
        int[] members = [SyntheticFamily.Extrusion, 40, 41, 42, 43, 44, SyntheticFamily.TopSketch, 61, 62, 63, 64];
        return records with
        {
            Referrers =
            [
                .. records.Referrers,
                .. new[] { 42, 43, 44, 62, 63, 64 }.Select(line => new FamilyReferrer(line, "CurveElem", "CurveElemDriver.EndInfo.m_elemId", line + 1)),
                .. members.Select(member => new FamilyReferrer(Group, "ElementGroup", FamilyEmptyContent.GroupMemberField, member)),
            ],
        };
    }

    private static double[] Xs(FamilyRecords records, double width)
    {
        var model = Built(records);
        var solution = FamilySolver.Solve(model, new Dictionary<long, double> { [Width] = width, [Height] = 2 });
        Assert.Null(solution.Refusal);
        var extrusion = Assert.Single(model.Extrusions);
        return [.. extrusion.Loops[0].Concat(extrusion.Blend!.Loop).Select(corner => Math.Round(solution.Positions![corner.X], 9))];
    }

    // Without the group the loose lines stand where the file draws them and a type that moves the right side is refused; a group
    // moves as one piece, so they go with it.
    [Fact]
    public void TheLinesOfAGroupGoTogetherWhereNoRelationPlacesOne()
    {
        var alone = SyntheticFamily.Blend().Without(33).Without(71).Without(73);
        Assert.Equal("underdetermined", FamilySolver.Solve(Built(alone), new Dictionary<long, double> { [Width] = 4, [Height] = 2 }).Refusal?.Code);

        // The right side is 1.5 as the file has it and 2 with the width 4: the whole group goes 0.5.
        Assert.Equal([-1.5, 1.5, 1.5, -1.5, -1, 1, 1, -1], Xs(Grouped(), 3));
        Assert.Equal([-1, 2, 2, -1, -0.5, 1.5, 1.5, -0.5], Xs(Grouped(), 4));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConflictingExternalHoldsCannotStretchAGroup(bool reverseMembers)
    {
        var grouped = Grouped();
        var left = SyntheticFamily.Blend().Dimensions.Single(dimension => dimension.Id == 33);
        var members = grouped.Referrers.Where(reference => reference.RecordId == Group);
        var records = grouped with
        {
            Dimensions = [.. grouped.Dimensions, left],
            Referrers = [.. grouped.Referrers.Where(reference => reference.RecordId != Group), .. reverseMembers ? members.Reverse() : members],
        };
        var model = Built(records);

        Assert.Equal("inconsistent", FamilySolver.Solve(model, new Dictionary<long, double> { [Width] = 4, [Height] = 2 }, keepStored: true).Refusal?.Code);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PerpendicularSketchesRequireOneTranslationForBothForms(bool conflictingHolds)
    {
        var grouped = Grouped();
        var leaf = SyntheticFamily.Leaf();
        const int form = 150, sketch = 140;
        double[] OnYZ(double[] point) => [5, point[0], point[1]];
        var other = leaf.Extrusions[0] with
        {
            Id = form, SketchId = sketch, PlaneOrigin = [5, 0, 0], PlaneNormal = [1, 0, 0], PlaneHost = new(3, 0, -1),
            ProfileCurves = leaf.Extrusions[0].ProfileCurves.ToDictionary(pair => pair.Key, pair => pair.Value with { LineId = pair.Value.LineId + 100 }),
        };
        var records = grouped with
        {
            Extrusions = [.. grouped.Extrusions, other],
            Lines = [.. grouped.Lines, .. leaf.Lines.Select(line => line with
            {
                Id = line.Id + 100, SketchId = sketch, Start = OnYZ(line.Start), End = OnYZ(line.End),
            })],
            Joints = [.. grouped.Joints, .. leaf.Joints.Select(joint => joint with { LineId = joint.LineId + 100, OtherLineId = joint.OtherLineId + 100 })],
            Constraints = [.. grouped.Constraints, .. leaf.Constraints.Select(constraint => constraint with { SketchId = sketch })],
            Dimensions = [.. grouped.Dimensions,
                .. conflictingHolds ? SyntheticFamily.Blend().Dimensions.Where(dimension => dimension.Id is 33 or 71 or 73) : []],
            Referrers = [.. grouped.Referrers,
                new(form, "ExtrusionElem", "ExtrusionElemExtrusionHelper.ExtrusionHelper.m_sketchId", sketch),
                new(sketch, "VarSketch", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", 141),
                .. leaf.Joints.Select(joint => new FamilyReferrer(joint.LineId + 100, "CurveElem", "CurveElemDriver.EndInfo.m_elemId", joint.OtherLineId + 100)),
                .. new[] { form, sketch, 141, 142, 143, 144 }.Select(id => new FamilyReferrer(Group, "ElementGroup", FamilyEmptyContent.GroupMemberField, id)),
            ],
        };
        var model = Built(records);
        Assert.Null(FamilySolver.Solve(model, new Dictionary<long, double> { [Width] = 3, [Height] = 2 }, keepStored: true).Refusal);
        var changed = FamilySolver.Solve(model, new Dictionary<long, double> { [Width] = 4, [Height] = 2 }, keepStored: true);
        if (conflictingHolds)
        {
            Assert.Equal("inconsistent", changed.Refusal?.Code);
            return;
        }
        Assert.Null(changed.Refusal);
        var positions = Assert.IsType<double[]>(changed.Positions);
        var extruded = Assert.Single(model.Extrusions, item => item.ElementId == form);
        Assert.Equal(5.5, positions[extruded.Start], 9);
        Assert.Equal(7.5, positions[extruded.End], 9);
        var blend = Assert.Single(model.Extrusions, item => item.ElementId == SyntheticFamily.Extrusion);
        Assert.Equal([-1, 2, 2, -1, -0.5, 1.5, 1.5, -0.5],
            blend.Loops[0].Concat(blend.Blend!.Loop).Select(corner => Math.Round(positions[corner.X], 9)).ToArray());
    }

    [Fact]
    public void ChangingTheHeightCannotStretchAGroupedForm()
    {
        var model = Built(Grouped());
        Assert.Null(FamilySolver.Solve(model, new Dictionary<long, double> { [Width] = 3, [Height] = 2 }, keepStored: true).Refusal);
        Assert.Equal("inconsistent", FamilySolver.Solve(model, new Dictionary<long, double> { [Width] = 3, [Height] = 3 }, keepStored: true).Refusal?.Code);
    }

    private static FamilyReferrer OfType(int group) =>
        new(group, "ElementGroup", "GroupAssocMembership.GroupMembership.m_groupId", Group + 1);

    // The grouped blend whose top stands as far from its bottom as the parameter Offset says, in the only group placed of its type.
    private static FamilyRecords Long(bool topAligned = false)
    {
        var records = Grouped().Add(OfType(Group));
        return (topAligned ? records : records.Without(34)) with
        {
            GroupTypeIds = new HashSet<int> { Group + 1, Group + 3 },
            Associations = [new(SyntheticFamily.Extrusion, (long)BuiltInParameter.BLEND_END_PARAM, Offset)],
        };
    }

    // Another group stops the stretch unless it is known to be of another type.
    [Theory]
    [InlineData("none", true)]
    [InlineData("of another type", true)]
    [InlineData("of its type", false)]
    [InlineData("of no type", false)]
    [InlineData("of an unresolved type", false)]
    [InlineData("of a missing type", false)]
    [InlineData("of the wrong class", false)]
    [InlineData("of two types", false)]
    public void AParameterGivesTheLengthOfTheFormOfTheOnlyGroupOfItsType(string peer, bool stretches)
    {
        var records = Long();
        if (peer != "none")
            records = records.Add(new FamilyReferrer(Group + 2, "ElementGroup", FamilyEmptyContent.GroupMemberField, 999))
                .Add(new FamilyReferrer(999, "LinearDimString", "Element.m_id", 999));
        if (peer == "of its type") records = records.Add(OfType(Group + 2));
        if (peer == "of another type") records = records.Add(OfType(Group + 2) with { TargetId = Group + 3 });
        if (peer == "of an unresolved type") records = records.Add(OfType(Group + 2) with { TargetId = int.MinValue });
        if (peer == "of a missing type") records = records.Add(OfType(Group + 2) with { TargetId = Group + 4 });
        if (peer == "of the wrong class") records = records.Add(OfType(Group + 2) with { TargetId = 999 });
        if (peer == "of two types") records = records.Add(OfType(Group + 2)).Add(OfType(Group + 2) with { TargetId = Group + 3 });
        var model = Built(records);

        var solution = FamilySolver.Solve(model, new Dictionary<long, double> { [Width] = 4, [Height] = 2, [Offset] = 3 }, keepStored: true);

        Assert.Equal(stretches ? null : "inconsistent", solution.Refusal?.Code);
        if (!stretches) return;
        var form = Assert.Single(model.Extrusions);
        Assert.Equal(0, solution.Positions![form.Start], 9);
        Assert.Equal(3, solution.Positions[form.End], 9);
        Assert.Equal([-1, 2, 2, -1], form.Loops[0].Select(corner => Math.Round(solution.Positions[corner.X], 9)));
    }

    // A group whose type is not known could be of the type of any other.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AGroupOfNoKnownTypeDoesNotStretch(bool unresolved)
    {
        var records = Long();
        records = records with { Referrers = [.. records.Referrers.Where(referrer => referrer != OfType(Group))] };
        if (unresolved) records = records.Add(OfType(Group) with { TargetId = int.MinValue });

        Assert.Equal("inconsistent", FamilySolver.Solve(Built(records),
            new Dictionary<long, double> { [Width] = 3, [Height] = 2, [Offset] = 3 }, keepStored: true).Refusal?.Code);
    }

    // Revit was seen to stretch a group by a parameter of the form alone, not by what holds a cap.
    [Fact]
    public void ACapThatARelationHoldsAsWellDoesNotStretchTheGroup() =>
        Assert.Equal("inconsistent", FamilySolver.Solve(Built(Long(topAligned: true)),
            new Dictionary<long, double> { [Width] = 3, [Height] = 3, [Offset] = 3 }, keepStored: true).Refusal?.Code);

    [Fact]
    public void AFormHeldByOneCapMovesAsAWholeInTheOnlyGroupOfItsType()
    {
        var records = Grouped().Add(OfType(Group));
        // The sketch stands on a plane that nothing else holds.
        var model = Built(records with
        {
            Planes = [.. records.Planes, new(11, "RefPlane", 12, [0, 0, 0], [0, 0, 1])],
            Extrusions = [records.Extrusions[0] with { PlaneHost = new(11, 0, -1) }],
        });

        var solution = FamilySolver.Solve(model, new Dictionary<long, double> { [Width] = 3, [Height] = 3 }, keepStored: true);

        Assert.Null(solution.Refusal);
        var form = Assert.Single(model.Extrusions);
        Assert.Equal(1, solution.Positions![form.Start], 9);
        Assert.Equal(3, solution.Positions[form.End], 9);
    }

    // Two forms of a group keep their places to each other, also in the only group of its type.
    [Fact]
    public void AGroupOfTwoFormsDoesNotStretch()
    {
        var records = Long();
        var blend = Assert.Single(records.Extrusions);
        var twin = blend with { Id = blend.Id + 100 };
        records = records with { Extrusions = [blend, twin] };
        records = records.Add(new FamilyReferrer(twin.Id, "BlendElem", "ExtrusionElemExtrusionHelper.ExtrusionHelper.m_sketchId", twin.SketchId))
            .Add(new FamilyReferrer(Group, "ElementGroup", FamilyEmptyContent.GroupMemberField, twin.Id));

        Assert.Equal("inconsistent", FamilySolver.Solve(Built(records),
            new Dictionary<long, double> { [Width] = 3, [Height] = 2, [Offset] = 3 }, keepStored: true).Refusal?.Code);
    }

    [Fact]
    public void AGroupWithAMemberOfNoKnownKindIsNotRead() =>
        AssertRefused(Grouped().Add(new FamilyReferrer(Group, "ElementGroup", FamilyEmptyContent.GroupMemberField, 999)),
            "unrecognized-reference", "ElementGroup 900");

    [Fact]
    public void AGroupThatSomethingElseNamesIsNotRead() =>
        AssertRefused(Grouped().Add(new FamilyReferrer(998, "Pattern", "Pattern.m_groupId", Group)), "unrecognized-reference", "ElementGroup 900");

    [Fact]
    public void AGroupWhoseLengthAParameterGivesIsNotRead()
    {
        // A dimension inside the group that a label gives a length: the group would have to stretch.
        var records = Grouped();
        var labelled = SyntheticFamily.Linear(950, 0, 8, [(44, 0, -1), (42, 0, -1)], [0], [Offset], [3]);
        AssertRefused(records.Add(labelled).Add(new FamilyReferrer(950, "LinearDimString", "GeomSegInPlaneRef.GeomRef.m_elemId", 44))
            .Add(new FamilyReferrer(Group, "ElementGroup", FamilyEmptyContent.GroupMemberField, 950)),
            "unrecognized-reference", "ElementGroup 900");
    }
}
