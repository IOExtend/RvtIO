using OpenMcdf;
using RvtIO.BuiltIns;
using RvtIO.Families;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Writing;
using Xunit;
using Back = RvtIO.Tests.SchemaStreamEditorTests.Back;
using Fld = RvtIO.Tests.SchemaStreamEditorTests.Fld;
using NoRef = RvtIO.Tests.SchemaStreamEditorTests.NoRef;

namespace RvtIO.Tests.Families;

/// <summary>A sweep whose 3D path is read from a synthetic family file: an ordinary line picked from a sketch, or the edge of a
/// cap of an extrusion, with a key of a line above Int32.MaxValue.</summary>
public class FamilyCapEdgeReaderTests
{
    private const int OwnerId = 70, SweepId = 51, PathId = 59, MemberId = 57;
    private const int AnchorMemberId = 58, AnchorLineId = 1;
    private const int PathSketchId = 60, ProfileSketchId = 160, ProfileLineId = 161;
    private const int ExtrusionId = 150, SketchPlaneId = 90, ViewId = 91;
    private const int Plane0 = 80, Plane1 = 81, Plane2 = 82;
    private const int ProfileCurveTag = 0, PathCurveTag = 10, EdgeTag = 20;
    private const long Wide = (1L << 32);

    // The sketch keeps the chord where the profile holds a spline: the line is no straight line of the shape.
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void ALineWhoseProfileCurveIsASplineIsNotStraight(bool spline, bool straight)
    {
        string path = TestFiles.Scratch($"cap-edge-reader-{Guid.NewGuid():N}.rfa");
        try
        {
            SyntheticFamilyFile.Write(path, true, ProfileLineId, 65, ProfileLineId, spline: spline);
            using var root = RootStorage.OpenRead(path);
            var ids = new ElementIdMap([]);
            long[] owners = [OwnerId, SketchPlaneId, Plane0, Plane1, Plane2, ProfileSketchId, ProfileLineId, SweepId, PathId, MemberId, 65, ExtrusionId];
            var elements = owners.ToDictionary(id => (int)id, _ => new Element());

            var records = FamilyRelationReader.Read(root, elements, ids, OwnerId, null,
                [Form(ExtrusionId, "ExtrusionElem"), Form(SweepId, "SweepElem")])!;

            Assert.Equal(straight, records.Lines.Single(line => line.Id == ProfileLineId).IsStraight);
        }
        finally { File.Delete(path); }
    }

    // A free form stands where the file has it as an import does, but not a void one and not one that a combination joins.
    [Theory]
    [InlineData(FamilyRules.FreeFormClass, false, false, true, true)]
    [InlineData(FamilyRules.FreeFormClass, true, false, false, false)]
    [InlineData(FamilyRules.FreeFormClass, false, true, false, false)]
    [InlineData(FamilyRules.ImportClass, false, false, true, false)]
    public void APlainFreeFormIsAnImport(string className, bool cutting, bool member, bool import, bool freeForm)
    {
        string path = TestFiles.Scratch($"cap-edge-reader-{Guid.NewGuid():N}.rfa");
        try
        {
            SyntheticFamilyFile.Write(path, false, 61, 65, ProfileLineId);
            using var root = RootStorage.OpenRead(path);
            var elements = new[] { SweepId, 65 }.ToDictionary(id => id, id => new Element { Id = id });

            var records = FamilyRelationReader.Read(root, elements, new ElementIdMap([]), OwnerId, null,
                [new(65, className, true, true, cutting, true, false, CombinationMember: member)])!;

            Assert.Equal(import, records.Imports!.Contains(65));
            Assert.Equal(freeForm, records.FreeForms.Contains(65));
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(false, true, false)]  // ordinary path, wide key on the picked line
    [InlineData(false, false, true)]  // ordinary path, wide key on an unrelated line of another sketch
    [InlineData(true, true, false)]   // cap-edge path, wide key on the extrusion profile line
    public void AWideLineKeyDoesNotRefuseAPickedPath(bool capEdge, bool widePicked, bool wideOther)
    {
        long pathLineSource = !capEdge && widePicked ? Wide + 61 : 61;
        long profileSource = capEdge && widePicked ? Wide + ProfileLineId : ProfileLineId;
        long otherSource = wideOther ? Wide + 65 : 65;
        var rows = new[] { pathLineSource, profileSource, otherSource }
            .Where(id => id > int.MaxValue).Distinct().Select(id => new ElemTableLayout.Row(id, id, 0, 0, 0, 0)).ToArray();
        var ids = new ElementIdMap(rows);
        int Local(long source) => ids.TryGetKey(source, out int key) ? key : throw new InvalidOperationException($"{source} has no key");

        string path = TestFiles.Scratch($"cap-edge-reader-{Guid.NewGuid():N}.rfa");
        try
        {
            SyntheticFamilyFile.Write(path, capEdge, pathLineSource, otherSource, profileSource);
            using var root = RootStorage.OpenRead(path);
            long[] owners = [OwnerId, SketchPlaneId, Plane0, Plane1, Plane2, ProfileSketchId, profileSource, SweepId,
                PathId, MemberId, otherSource, pathLineSource, PathSketchId, ExtrusionId];
            var elements = owners.Distinct().ToDictionary(Local, _ => new Element());
            FamilyElementFacts[] facts = capEdge
                ? [Form(ExtrusionId, "ExtrusionElem"), Form(SweepId, "SweepElem")]
                : [Form(SweepId, "SweepElem")];

            var records = FamilyRelationReader.Read(root, elements, ids, OwnerId, null, facts)!;

            Assert.NotNull(records);
            Assert.Empty(records.UnsupportedContent);
            var sweep = Assert.Single(records.Sweeps!);
            Assert.Single(sweep.Path);
            if (capEdge)
            {
                var copy = Assert.Single(records.EdgeCopies);
                Assert.Equal(Local(ExtrusionId), copy.Value.ExtrusionId);
                Assert.Equal(Local(profileSource), copy.Value.SourceLine);
                Assert.True(copy.Value.EndCap);
                Assert.Equal(copy.Key, sweep.Path[0].LineId);
                Assert.True(copy.Key < 0);
                Assert.DoesNotContain(records.Lines, line => line.Id == copy.Key && !records.EdgeCopies.ContainsKey(line.Id));
            }
            else
            {
                Assert.Empty(records.EdgeCopies);
                Assert.Equal(Local(pathLineSource), sweep.Path[0].LineId);
                // The member of the path names the line, which an anchor of an undrawn sweep is checked by.
                Assert.Contains(records.Referrers, r => r.Field == "Path3dMembership.GroupMembership.m_groupId"
                    && r.RecordId == Local(MemberId) && r.TargetId == Local(PathId));
                Assert.Contains(records.Referrers, r => r.Field == "EdgeRefCurveData.GeomRef.m_elemId"
                    && r.RecordId == Local(MemberId) && r.TargetId == Local(pathLineSource));
            }
            // The sweep names its path, which the path of an undrawn sweep is known by.
            Assert.Contains(records.Referrers, r => r.Field == "SweepElem.m_path3dId"
                && r.RecordId == Local(SweepId) && r.TargetId == Local(PathId));
        }
        finally
        {
            File.Delete(path);
        }
    }

    // A type keeps a copy of what it places (a group type, its members), whose records name the family but not its elements: the
    // copy is no form or line of the family, and leaves its content known. The record alone may name its owner where the
    // element list does not.
    [Theory]
    [InlineData(-1, -1, true)]
    [InlineData(500, 500, false)]
    [InlineData(-1, 500, false)]
    public void WhatATypeKeepsUnplacedIsNoElementOfTheFamily(int listedOwner, long recordOwner, bool read)
    {
        string path = TestFiles.Scratch($"cap-edge-reader-{Guid.NewGuid():N}.rfa");
        try
        {
            SyntheticFamilyFile.Write(path, false, 61, 65, ProfileLineId, unplacedOwner: recordOwner);
            using var root = RootStorage.OpenRead(path);
            var elements = new[] { SweepId, 65 }.ToDictionary(id => id, id => new Element { Id = id, SerializedUnplacedOwnerId = listedOwner });
            var info = new RevitFileInfo { Elements = [.. elements.Values] };

            var family = FamilyRecordReader.Read(root, info, new ElementIdMap([]), OwnerId, null);
            var records = FamilyRelationReader.Read(root, elements, new ElementIdMap([]), OwnerId, null, [])!;

            Assert.True(family.ElementRecordsRead);
            Assert.Equal(read ? [SweepId] : [], family.Elements.Select(fact => fact.ElementId));
            Assert.Equal(read, records.Lines.Any(line => line.Id == 65));
        }
        finally
        {
            File.Delete(path);
        }
    }

    // Several partitions can hold an element with no route to its current record. Copies that disagree on whether a type keeps
    // it leave it unrecognised, whichever the scan meets first.
    [Theory]
    [InlineData(null, 500, -1, true)]
    [InlineData(null, -1, 500, true)]
    [InlineData(500, 500, -1, true)]
    [InlineData(500, -1, 500, true)]
    [InlineData(null, 500, 500, false)]
    [InlineData(500, 500, 500, false)]
    public void CopiesThatDisagreeOnWhatATypeKeepsLeaveTheElementUnrecognised(
        int? listedOwner, long first, long later, bool unrecognised)
    {
        string path = TestFiles.Scratch($"cap-edge-reader-{Guid.NewGuid():N}.rfa");
        try
        {
            SyntheticFamilyFile.Write(path, false, 61, 65, ProfileLineId, unplacedOwner: first, laterUnplacedOwner: later);
            using var root = RootStorage.OpenRead(path);
            var elements = new[] { SweepId, 65 }.ToDictionary(id => id,
                id => new Element
                {
                    Id = id, SerializedFamilyId = OwnerId, SerializedUnplacedOwnerId = listedOwner,
                    NativeRootClassName = id == SweepId ? "SweepElem" : "CurveElem",
                });
            var info = new RevitFileInfo { Elements = [.. elements.Values] };

            var family = FamilyRecordReader.Read(root, info, new ElementIdMap([]), OwnerId, null);
            var records = FamilyRelationReader.Read(root, elements, new ElementIdMap([]), OwnerId, null, [])!;

            Assert.True(family.ElementRecordsRead);
            Assert.Equal(unrecognised ? [SweepId] : [], family.Elements.Select(fact => fact.ElementId));
            Assert.All(family.Elements, fact => Assert.Null(fact.ShownInFine));
            Assert.Equal(unrecognised, records.UnsupportedContent.Contains("record of CurveElem 65"));
            Assert.DoesNotContain(records.Lines, line => line.Id == 65);
        }
        finally
        {
            File.Delete(path);
        }
    }

    // Copies of an element that differ only in their payload are judged by their placement alone: a type keeps the element
    // when every copy names a positive owner. A copy that names none leaves the element unrecognised.
    [Theory]
    [InlineData(500, 500, false)]
    [InlineData(500, 501, false)]
    [InlineData(501, 500, false)]
    [InlineData(500, -1, true)]
    [InlineData(-1, -1, true)]
    public void CopiesThatDifferOnlyInPayloadAgreeOnWhatATypeKeeps(long first, long later, bool unrecognised)
    {
        string path = TestFiles.Scratch($"cap-edge-reader-{Guid.NewGuid():N}.rfa");
        try
        {
            SyntheticFamilyFile.Write(path, false, 61, 65, ProfileLineId, unplacedOwner: first, laterUnplacedOwner: later,
                laterProfileOffset: 0.5);
            using var root = RootStorage.OpenRead(path);
            var elements = new[] { SweepId, 65 }.ToDictionary(id => id,
                id => new Element
                {
                    Id = id, SerializedFamilyId = OwnerId, NativeRootClassName = id == SweepId ? "SweepElem" : "CurveElem",
                });
            var info = new RevitFileInfo { Elements = [.. elements.Values] };

            var family = FamilyRecordReader.Read(root, info, new ElementIdMap([]), OwnerId, null);
            var records = FamilyRelationReader.Read(root, elements, new ElementIdMap([]), OwnerId, null, [])!;

            Assert.True(family.ElementRecordsRead);
            Assert.Equal(unrecognised ? [SweepId] : [], family.Elements.Select(fact => fact.ElementId));
            Assert.Equal(unrecognised, records.UnsupportedContent.Any(content => content == $"record of SweepElem {SweepId}"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(500, false, true)]
    [InlineData(500, true, false)]
    [InlineData(-1, true, false)]
    public void UnlistedSweepRequiresACompleteRecordToBeExcluded(long owner, bool truncate, bool complete)
    {
        string path = TestFiles.Scratch($"cap-edge-reader-{Guid.NewGuid():N}.rfa");
        try
        {
            SyntheticFamilyFile.Write(path, false, 61, 65, ProfileLineId, unplacedOwner: owner, truncateSweep: truncate);
            using var root = RootStorage.OpenRead(path);
            var family = FamilyRecordReader.Read(root, new RevitFileInfo { Elements = [] }, new ElementIdMap([]), OwnerId, null);

            Assert.Equal(complete, family.ElementRecordsRead);
            Assert.Empty(family.Elements);
        }
        finally
        {
            File.Delete(path);
        }
    }

    // A material whose copies differ is left unread only where every copy is a material that walks exactly, whichever the
    // scan meets first.
    [Theory]
    [InlineData("material", "other material", false)]
    [InlineData("material", "truncated", true)]
    [InlineData("truncated", "material", true)]
    [InlineData("material", "sweep", true)]
    [InlineData("sweep", "material", true)]
    public void AMaterialIsLeftUnreadOnlyWhereEveryCopyIsOne(string first, string later, bool unrecognised)
    {
        string path = TestFiles.Scratch($"cap-edge-reader-{Guid.NewGuid():N}.rfa");
        try
        {
            SyntheticFamilyFile.WriteCopies(path, first, later);
            using var root = RootStorage.OpenRead(path);
            var elements = new Dictionary<int, Element> { [65] = new() { Id = 65, SerializedFamilyId = OwnerId } };

            var records = FamilyRelationReader.Read(root, elements, new ElementIdMap([]), OwnerId, null, [])!;

            Assert.Equal(unrecognised, records.UnsupportedContent.Any(content => content.EndsWith(" 65", StringComparison.Ordinal)));
        }
        finally
        {
            File.Delete(path);
        }
    }

    // The offset a profile is placed with is float noise when it is none; a real offset, or one that is not a number, is not computed.
    [Theory]
    [InlineData(0, true)]
    [InlineData(2e-14, true)]
    [InlineData(-5e-10, true)]
    [InlineData(1e-6, false)]
    [InlineData(-0.01, false)]
    [InlineData(double.NaN, false)]
    public void OnlyFloatNoiseIsNoProfileOffset(double offset, bool read)
    {
        string path = TestFiles.Scratch($"cap-edge-reader-{Guid.NewGuid():N}.rfa");
        try
        {
            SyntheticFamilyFile.Write(path, false, 61, 65, ProfileLineId, profileOffset: offset);
            using var root = RootStorage.OpenRead(path);
            long[] owners = [OwnerId, SketchPlaneId, Plane0, Plane1, Plane2, ProfileSketchId, ProfileLineId, SweepId,
                PathId, MemberId, 65, 61, PathSketchId];
            var elements = owners.ToDictionary(id => (int)id, _ => new Element());

            var records = FamilyRelationReader.Read(root, elements, new ElementIdMap([]), OwnerId, null, [Form(SweepId, "SweepElem")])!;

            Assert.Equal(read, records.Sweeps!.Count == 1);
        }
        finally
        {
            File.Delete(path);
        }
    }

    // A path cut into segments is read with the largest angle a piece of an arc of it may turn, and not without one.
    [Theory]
    [InlineData(null, true, 0.0)]
    [InlineData(0.7854, true, 0.7854)]
    [InlineData(0.0, false, 0.0)]
    [InlineData(3.2, false, 0.0)]
    [InlineData(double.NaN, false, 0.0)]
    public void APathCutIntoSegmentsIsReadWithItsLargestAngle(double? maxSegment, bool read, double expected)
    {
        string path = TestFiles.Scratch($"cap-edge-reader-{Guid.NewGuid():N}.rfa");
        try
        {
            SyntheticFamilyFile.Write(path, false, 61, 65, ProfileLineId, maxSegment: maxSegment);
            using var root = RootStorage.OpenRead(path);
            long[] owners = [OwnerId, SketchPlaneId, Plane0, Plane1, Plane2, ProfileSketchId, ProfileLineId, SweepId,
                PathId, MemberId, 65, 61, PathSketchId];
            var elements = owners.ToDictionary(id => (int)id, _ => new Element());

            var records = FamilyRelationReader.Read(root, elements, new ElementIdMap([]), OwnerId, null, [Form(SweepId, "SweepElem")])!;

            Assert.Equal(read, records.Sweeps!.Count == 1);
            if (read) Assert.Equal(expected, Assert.Single(records.Sweeps).MaxSegment, 1e-12);
        }
        finally
        {
            File.Delete(path);
        }
    }

    // The plane of a plan view of the family is no plane a dimension moves, so a sketch standing on it follows nothing; the plane of
    // another element named in its place is not known.
    [Theory]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public void AProfileOnThePlaneOfAPlanViewFollowsNothing(int sketchPlaneOn, bool read)
    {
        string path = TestFiles.Scratch($"cap-edge-reader-{Guid.NewGuid():N}.rfa");
        try
        {
            SyntheticFamilyFile.Write(path, true, 61, 65, ProfileLineId, sketchPlaneOn: sketchPlaneOn);
            using var root = RootStorage.OpenRead(path);
            long[] owners = [OwnerId, SketchPlaneId, Plane0, Plane1, Plane2, ProfileSketchId, ProfileLineId, SweepId,
                PathId, MemberId, 65, 61, PathSketchId, ViewId, ExtrusionId];
            var elements = owners.ToDictionary(id => (int)id, _ => new Element());

            var records = FamilyRelationReader.Read(root, elements, new ElementIdMap([]), OwnerId, null,
                [Form(ExtrusionId, "ExtrusionElem"), Form(SweepId, "SweepElem")])!;

            Assert.True(read == (records.Extrusions.Count == 1), string.Join(" | ", records.UnsupportedContent));
            if (sketchPlaneOn == 1) Assert.Null(Assert.Single(records.Extrusions).PlaneHost);
            if (!read) Assert.Contains(records.UnsupportedContent, text => text.Contains("OnDBViewPlaneRef of sketch plane"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    // A profile field of a swept blend that the file does not hold, or holds more than once, leaves the blend unread; its
    // plane ids being intact does not let the second profile be indexed past the fields captured for the two.
    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void ASweptBlendWhoseProfileFieldIsMissingOrRepeatedIsNotRead(int thirdPlaneCopies)
    {
        string path = TestFiles.Scratch($"swept-blend-reader-{Guid.NewGuid():N}.rfa");
        try
        {
            SyntheticFamilyFile.WriteBlend(path, thirdPlaneCopies);
            using var root = RootStorage.OpenRead(path);
            int[] owners = [OwnerId, SketchPlaneId, Plane0, Plane1, Plane2, PathSketchId, 61, SweepId, PathId, MemberId];
            var elements = owners.ToDictionary(id => id, _ => new Element());

            var records = Assert.IsType<FamilyRecords>(FamilyRelationReader.Read(root, elements, new ElementIdMap([]), OwnerId, null,
                [Form(SweepId, "SweptBlendElem")]));

            Assert.Empty(records.LoadedBlends);
            Assert.Empty(records.Sweeps!);
            Assert.Contains(records.UnsupportedContent, text => text.Contains("profiles of swept blend 51"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    // A member that refers to nothing but the members of its path was drawn: the path takes the plane its curves lie in, which a
    // path that runs in one line leaves open.
    [Fact]
    public void ADrawnPathInOneLineHasNoPlaneAndIsNotRead()
    {
        string path = TestFiles.Scratch($"cap-edge-reader-{Guid.NewGuid():N}.rfa");
        try
        {
            SyntheticFamilyFile.Write(path, false, 61, 65, ProfileLineId, drawn: true);
            using var root = RootStorage.OpenRead(path);
            long[] owners = [OwnerId, SketchPlaneId, Plane0, Plane1, Plane2, ProfileSketchId, ProfileLineId, SweepId,
                PathId, MemberId, 65, 61, PathSketchId];
            var elements = owners.ToDictionary(id => (int)id, _ => new Element());

            var records = FamilyRelationReader.Read(root, elements, new ElementIdMap([]), OwnerId, null, [Form(SweepId, "SweepElem")])!;

            Assert.Empty(records.Sweeps!);
            Assert.Contains(records.UnsupportedContent, text => text.Contains("more than one plane"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void DifferentIdsThatNoElementHasAreReadAsOneUnresolvedKey()
    {
        string path = TestFiles.Scratch($"cap-edge-reader-{Guid.NewGuid():N}.rfa");
        try
        {
            SyntheticFamilyFile.Write(path, false, 61, 65, ProfileLineId, Wide + 900, Wide + 901);
            using var root = RootStorage.OpenRead(path);
            long[] owners = [OwnerId, SketchPlaneId, Plane0, Plane1, Plane2, ProfileSketchId, ProfileLineId, SweepId,
                PathId, MemberId, 65, 61, PathSketchId];
            var elements = owners.ToDictionary(id => (int)id, _ => new Element());

            var records = FamilyRelationReader.Read(root, elements, new ElementIdMap([]), OwnerId, null, [Form(SweepId, "SweepElem")])!;

            Assert.Contains(records.Referrers, r => r.Field == "ProfileData.m_profileSketchId"
                && r.RecordId == SweepId && r.TargetId == int.MinValue);
            Assert.Contains(records.Referrers, r => r.Field == "SketchBase.m_userId"
                && r.RecordId == PathId && r.TargetId == int.MinValue);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>What keeps the member table of a path from saying which member a curve uses.</summary>
    public enum PathDefect { None, RepeatedTag, NoMemberTable, CurveTagOutsideTable }

    [Theory]
    [InlineData(false, false, PathDefect.None)] // membership backlink only
    [InlineData(true, false, PathDefect.None)]  // in the member table, but not named by a curve tag
    [InlineData(true, true, PathDefect.None)]   // named by the curve tag
    // The curve may pick the line, but which member it uses is not known: every line a linked member names may be picked.
    [InlineData(true, true, PathDefect.RepeatedTag)]
    [InlineData(true, true, PathDefect.NoMemberTable)]
    [InlineData(true, true, PathDefect.CurveTagOutsideTable)]
    public void OnlyALineSelectedByACurveTagOfAnUndrawnPathLosesItsAnchor(bool inTable, bool picked, PathDefect defect)
    {
        const int pathLine = 61, centre = 9;
        string path = TestFiles.Scratch($"undrawn-path-{Guid.NewGuid():N}.rfa");
        try
        {
            SyntheticFamilyFile.Write(path, false, pathLine, AnchorLineId, ProfileLineId,
                anchorMember: true, anchorInTable: inTable, picksAnchor: picked, defect: defect);
            using var root = RootStorage.OpenRead(path);
            int[] owners = [OwnerId, SketchPlaneId, Plane0, Plane1, Plane2, ProfileSketchId, ProfileLineId, SweepId,
                PathId, MemberId, AnchorMemberId, AnchorLineId, pathLine, PathSketchId];
            var elements = owners.ToDictionary(id => id, _ => new Element());
            var decoded = FamilyRelationReader.Read(root, elements, new ElementIdMap([]), OwnerId, null,
                [Form(SweepId, "SweepElem") with { ShownInFine = false, HiddenBySavedType = false }])!;
            Assert.Empty(decoded.UnsupportedContent);
            Assert.Empty(decoded.Sweeps!);
            Assert.Contains(SweepId, decoded.UndrawnForms!);
            Assert.Contains(decoded.Referrers, r => r == new FamilyReferrer(AnchorMemberId, "CurveElem",
                "Path3dMembership.GroupMembership.m_groupId", PathId));

            // Use the decoded path and model lines with the same extrusion and width relations in every case.
            var leaf = SyntheticFamily.HeldByModelLine();
            var records = decoded with
            {
                Lines = [.. leaf.Lines.Where(line => line.Id != -5), .. decoded.Lines.Where(line => line.SketchId == PathSketchId)],
                Extrusions = leaf.Extrusions,
                Joints = leaf.Joints,
                Planes = [.. leaf.Planes.Select(plane => plane.ElementId == AnchorLineId ? plane with { ElementId = centre } : plane)],
                Dimensions = [.. leaf.Dimensions.Select(d => d with
                {
                    References = [.. d.References.Select(r => r with
                    {
                        ElementId = r.ElementId switch { AnchorLineId => centre, -5 => AnchorLineId, _ => r.ElementId },
                    })],
                })],
                Referrers = [.. leaf.Referrers, .. decoded.Referrers.Where(r => r.RecordId is SweepId or PathId or MemberId or AnchorMemberId)],
            };
            var (model, refusal) = FamilyModelBuilder.Build(records);
            Assert.Null(refusal);
            Assert.NotNull(model);
            FamilySolution Solve(double width) => FamilySolver.Solve(model, new Dictionary<long, double> { [100] = width, [101] = 2 });
            Assert.Null(Solve(3).Refusal);
            var changed = Solve(4);
            if (picked)
                Assert.Equal(("unverified-anchor", "1"), (changed.Refusal?.Code, changed.Refusal?.Detail));
            else
            {
                Assert.Null(changed.Refusal);
                var loop = Assert.Single(Assert.Single(model.Extrusions).Loops);
                Assert.Equal([-2.5, 1.5, 1.5, -2.5], loop.Select(vertex => Math.Round(changed.Positions![vertex.X], 9)));
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AStraightSidedRevolutionProfileDoesNotNeedSplitCurveHistory(bool withHistory)
    {
        string path = TestFiles.Scratch($"revolution-{Guid.NewGuid():N}.rfa");
        try
        {
            SyntheticFamilyFile.WriteRevolution(path, withHistory);
            using var root = RootStorage.OpenRead(path);
            int[] owners = [OwnerId, SketchPlaneId, Plane0, ProfileSketchId, SweepId, .. Enumerable.Range(ProfileLineId, 5)];
            var elements = owners.ToDictionary(id => id, _ => new Element());
            var records = Assert.IsType<FamilyRecords>(FamilyRelationReader.Read(root, elements, new ElementIdMap([]), OwnerId, null,
                [Form(SweepId, "RevolutionElem")]));
            Assert.Empty(records.UnsupportedContent);
            var revolution = Assert.Single(records.Revolutions!);
            Assert.Equal(Enumerable.Range(ProfileLineId, 4), Assert.Single(revolution.Loops).Select(curve => curve.LineId));
        }
        finally
        {
            File.Delete(path);
        }
    }

    // On a flipped sketch plane a blend runs against the normal of the sketch, which still counts the ends of its arcs.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ABlendOnAFlippedPlaneRunsAgainstTheNormalOfItsSketch(bool flipped)
    {
        string path = TestFiles.Scratch($"blend-reader-{Guid.NewGuid():N}.rfa");
        try
        {
            SyntheticFamilyFile.WriteStraightBlend(path, flipped);
            using var root = RootStorage.OpenRead(path);
            int[] owners = [OwnerId, SketchPlaneId, Plane0, ProfileSketchId, PathSketchId, SweepId, .. Enumerable.Range(ProfileLineId, 8)];
            var elements = owners.ToDictionary(id => id, _ => new Element());

            var records = Assert.IsType<FamilyRecords>(FamilyRelationReader.Read(root, elements, new ElementIdMap([]), OwnerId, null,
                [Form(SweepId, "BlendElem")]));

            Assert.Empty(records.UnsupportedContent);
            var blend = Assert.Single(records.Extrusions!);
            Assert.Equal([0, 0, flipped ? -1.0 : 1], blend.PlaneNormal);
            Assert.Equal(flipped ? [0, 0, 1.0] : null, blend.SketchNormal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static FamilyElementFacts Form(int id, string className) =>
        new(id, className, IsForm: true, HasGeometry: true, Cutting: false, ShownInFine: true, HiddenBySavedType: null);

    private static class Ids
    {
        internal static int Identifier, ElementId, ContentMarker, ContentKey, SegmentMarker, SegmentCheckback, SignatureMarker;
        internal static int Element, FamilyBase, Family, FamilyTypeTable, FamilyTypePair;
        internal static int SweepElem, SweptBlendElem;
        internal static int SketchBase, Path3d, CurveLoop, CellList, GroupHelper, Path3dGroupHelper;
        internal static int ElementIdPlusIndex, ElementIdIndexPairSet;
        internal static int Plane, DatumPlane, RefPlaneBase, ProfileRefPlane, Sketch, SketchPlane;
        internal static int OneElementMovablePlaneRef, OnDBViewPlaneRef, DBViewPlan;
        internal static int GeomRef, GeomOnPlaneRef, DummyPlaneRef, CurveElem, CurveDriver, GInfo, GCurve, GLine, GHermiteSpline;
        internal static int GroupMembership, SketchMembership, Path3dMembership, EdgeRefCurveData;
        internal static int ProfileData, FaceHist, FaceHistEntry, EdgeHist, EdgeHistEntry;
        internal static int GeomGenerator, GeomStep, GenSweepGStep, ExtrusionGStep;
        internal static int ExtrusionHelper, ElementExtrusionHelper, ExtrusionElem, ParamValueDouble, ParamValueSetDouble;
        internal static int CurveHist, CurveHistEntry, RegenSketchCurvesGStep;
        internal static int MaterialElem;
        internal static int RevolutionElem, RevolutionCurveData, IndexJoinPair, BlendElem;
    }

    private static byte[] BuildSchema(bool withoutMemberTable = false, int thirdPlaneCopies = 1)
    {
        var schema = new SchemaStreamEditorTests.Writer();
        int next = 12;
        int Add(string name, int? baseId, params Fld[] fields)
        {
            int id = next++;
            schema.Top(new(name, baseId is int b ? new Back(b) : new NoRef(), 1, fields, []));
            return id;
        }
        Fld Ref(string name, int target) => new(name, 14, 0, 0, null, new Back(target));
        Fld Inline(string name, int target) => new(name, 14, 0, 0, null, new Back(target));
        Fld Ptr(string name, byte mods = 2) => new(name, 14, mods);
        Fld InlineArray(string name, int target) => new(name, 14, 0x50, 0, null, new Back(target));
        Fld PtrArray(string name) => new(name, 14, 0x51);
        Fld Fixed(string name, byte type, uint count) => new(name, type, 0x10, 0, count);
        Fld I(string name) => new(name, 4);
        Fld D(string name) => new(name, 7);
        Fld B(string name) => new(name, 1);

        Ids.Identifier = Add("Identifier", null, new Fld("m_id64", 11));
        Ids.ElementId = Add("ElementId", null, Ref("m_id", Ids.Identifier));
        Ids.ContentMarker = Add("ContentMarker", null);
        Ids.ContentKey = Add("ContentKey", null);
        Ids.SegmentMarker = Add("SegmentMarker", null);
        Ids.SegmentCheckback = Add("SegmentCheckback", null);
        Ids.SignatureMarker = Add("SignatureMarker", null);

        Ids.Element = Add("Element", null, Ptr("m_pParamValueSetDouble", 1), Ptr("m_cellList", 1),
            Ref("m_famId", Ids.ElementId), Ref("m_unplacedOwnerId", Ids.ElementId), B("m_locked"));
        Ids.FamilyBase = Add("FamilyBase", Ids.Element, Ptr("m_pFamilyTypes"));
        Ids.Family = Add("Family", Ids.FamilyBase);
        Ids.FamilyTypePair = Add("FamilyTypePair", null, new Fld("name", 8));
        Ids.FamilyTypeTable = Add("FamilyTypeTable", null, I("m_idx"), InlineArray("m_pairs", Ids.FamilyTypePair));

        Ids.SketchBase = Add("SketchBase", Ids.Element, Ref("m_userId", Ids.ElementId));
        Ids.CurveLoop = Add("CurveLoop", null, B("m_open"), PtrArray("m_curves"));
        Ids.Path3d = Add("Path3d", Ids.SketchBase, PtrArray("m_curveLoops"));
        Ids.CellList = Add("CellList", null, PtrArray("m_cells"));
        Ids.GroupHelper = withoutMemberTable ? Add("GroupHelper", null) : Add("GroupHelper", null, Ptr("m_pElemIdsPairSet", 1));
        Ids.Path3dGroupHelper = Add("Path3dGroupHelper", Ids.GroupHelper);
        Ids.ElementIdPlusIndex = Add("ElementIdPlusIndex", null, Ref("m_elementId", Ids.ElementId), I("m_index"));
        Ids.ElementIdIndexPairSet = Add("ElementIdIndexPairSet", null, InlineArray("m_data", Ids.ElementIdPlusIndex));

        Ids.Plane = Add("Plane", null, Fixed("m_origin", 7, 3), Fixed("m_xVec", 7, 3), Fixed("m_yVec", 7, 3));
        Ids.DatumPlane = Add("DatumPlane", Ids.Element, Ptr("m_pSurface", 1));
        Ids.RefPlaneBase = Add("RefPlaneBase", Ids.DatumPlane, I("m_refName"), B("m_definesOrigin"));
        Ids.ProfileRefPlane = Add("ProfileRefPlane", Ids.RefPlaneBase, Fixed("m_attachmentPoint", 7, 3),
            Ref("m_curveElemId", Ids.ElementId), Ref("m_masterPlaneId", Ids.ElementId));
        Ids.Sketch = Add("Sketch", Ids.Element, Ptr("m_pPlane", 1), Ref("m_sketchPlaneId", Ids.ElementId),
            Ptr("m_elemIdsPairSet"), PtrArray("m_absorbedCurves"));
        Ids.SketchPlane = Add("SketchPlane", Ids.Element, Ptr("m_oPlaneRef", 1), B("m_flipZ"));

        Ids.GeomRef = Add("GeomRef", null, Ref("m_elemId", Ids.ElementId), I("m_geomTag"), I("m_subTag"));
        Ids.GeomOnPlaneRef = Add("GeomOnPlaneRef", Ids.GeomRef);
        Ids.DummyPlaneRef = Add("DummyPlaneRef", Ids.GeomRef);
        Ids.OneElementMovablePlaneRef = Add("OneElementMovablePlaneRef", Ids.GeomRef, Ref("m_datumPlaneId", Ids.ElementId));
        Ids.OnDBViewPlaneRef = Add("OnDBViewPlaneRef", Ids.OneElementMovablePlaneRef);
        Ids.DBViewPlan = Add("DBViewPlan", Ids.Element);
        int endInfo = Add("EndInfo", null, Ref("m_elemId", Ids.ElementId), I("m_joinedEnd"));
        Ids.IndexJoinPair = Add("IndexJoinPair", null, InlineArray("m_joins", endInfo), I("m_index"));
        Ids.CurveDriver = Add("CurveDriver", null, Ptr("m_pCrv", 1), InlineArray("m_ends", Ids.IndexJoinPair));
        Ids.GInfo = Add("GInfo", null, I("m_tag"));
        Ids.GCurve = Add("GCurve", Ids.GInfo, Fixed("m_endParams", 7, 2));
        Ids.GLine = Add("GLine", Ids.GCurve, Fixed("m_origin", 7, 3), Fixed("m_dirVec", 7, 3));
        Ids.GHermiteSpline = Add("GHermiteSpline", Ids.GCurve);
        Ids.CurveElem = Add("CurveElem", Ids.Element, Ptr("m_pCurveDriver"));
        Ids.GroupMembership = Add("GroupMembership", null, Ref("m_groupId", Ids.ElementId));
        Ids.SketchMembership = Add("SketchMembership", Ids.GroupMembership);
        Ids.Path3dMembership = Add("Path3dMembership", Ids.GroupMembership);
        Ids.EdgeRefCurveData = Add("EdgeRefCurveData", null, Inline("m_geomRef", Ids.GeomRef));

        List<Fld> profileFields =
        [
            D("m_xOffset"), D("m_yOffset"), D("m_angle"),
            Ref("m_profileSketchId", Ids.ElementId), Ref("m_profileFamSymId", Ids.ElementId),
            Ref("m_profileRefPlaneId", Ids.ElementId),
        ];
        for (int i = 0; i < thirdPlaneCopies; i++) profileFields.Add(Ref("m_thirdRefPlaneId", Ids.ElementId));
        profileFields.Add(Ref("m_fourthRefPlaneId", Ids.ElementId));
        profileFields.Add(B("m_flippedX"));
        Ids.ProfileData = Add("ProfileData", null, [.. profileFields]);
        int genSweep = Add("GenSweep", Ids.Element);
        Ids.SweepElem = Add("SweepElem", genSweep, Inline("m_profileData", Ids.ProfileData),
            Ref("m_pathSketchId", Ids.ElementId), Ref("m_path3dId", Ids.ElementId), B("m_isTrajSegmented"), D("m_maxSegmentAngle"));
        Ids.SweptBlendElem = Add("SweptBlendElem", Ids.Element, InlineArray("m_profileData", Ids.ProfileData),
            Ref("m_pathSketchId", Ids.ElementId), Ref("m_path3dId", Ids.ElementId));

        Ids.FaceHist = Add("FaceHist", null, Fixed("m_keys", 4, 3));
        Ids.FaceHistEntry = Add("FaceHistEntry", null, I("m_id"), Inline("m_faceHist", Ids.FaceHist));
        Ids.EdgeHist = Add("EdgeHist", null, Fixed("m_keys", 4, 4));
        Ids.EdgeHistEntry = Add("EdgeHistEntry", null, I("m_id"), Inline("m_edgeHist", Ids.EdgeHist));
        Ids.GeomGenerator = Add("GeomGenerator", null, InlineArray("m_faceHistTable", Ids.FaceHistEntry),
            InlineArray("m_edgeHistTable", Ids.EdgeHistEntry));
        Ids.GeomStep = Add("GeomStep", Ids.GeomGenerator);
        Ids.GenSweepGStep = Add("GenSweepGStep", Ids.GeomStep);
        Ids.ExtrusionGStep = Add("ExtrusionGStep", Ids.GeomStep);

        Ids.ExtrusionHelper = Add("ExtrusionHelper", null, Ref("m_sketchId", Ids.ElementId));
        Ids.ElementExtrusionHelper = Add("ElementExtrusionHelper", Ids.ExtrusionHelper, PtrArray("m_pCurveLoops"));
        Ids.ParamValueDouble = Add("ParamValueDouble", null, D("m_value"), Ref("m_paramId", Ids.ElementId));
        Ids.ParamValueSetDouble = Add("ParamValueSetDouble", null, InlineArray("m_paramSet", Ids.ParamValueDouble));
        Ids.ExtrusionElem = Add("ExtrusionElem", Ids.Element, B("m_alwaysRefPlaneNorm"));
        Ids.CurveHist = Add("CurveHist", null, Fixed("m_keys", 4, 5));
        Ids.CurveHistEntry = Add("CurveHistEntry", null, I("m_id"), Inline("m_curveHist", Ids.CurveHist));
        Ids.RegenSketchCurvesGStep = Add("RegenSketchCurvesGStep", null, InlineArray("m_curves", Ids.CurveHistEntry));
        Ids.RevolutionElem = Add("RevolutionElem", Ids.Element, Ref("m_sketchId", Ids.ElementId));
        Ids.RevolutionCurveData = Add("RevolutionCurveData", null, B("m_axis"));
        Ids.MaterialElem = Add("MaterialElem", Ids.Element, I("m_fill"));
        Ids.BlendElem = Add("BlendElem", Ids.Element, new Fld("m_sketchIds", 14, 0x10, 0, 2, new Back(Ids.ElementId)));
        return schema.Build();
    }

    private sealed class Body
    {
        private readonly MemoryStream _stream = new();
        private readonly BinaryWriter _writer;
        private readonly List<Action<Body>> _queue = [];
        private Body() => _writer = new(_stream, System.Text.Encoding.Unicode, leaveOpen: true);
        private void Flush()
        {
            for (int i = 0; i < _queue.Count; i++) _queue[i](this);
        }
        internal static byte[] Root(Action<Body> fields)
        {
            var body = new Body();
            fields(body);
            body.Flush();
            return body._stream.ToArray();
        }
        internal void Id(long value) => _writer.Write(value);
        internal void Int(int value) => _writer.Write(value);
        internal void Double(double value) => _writer.Write(value);
        internal void Bool(bool value) => _writer.Write(value);
        internal void Count(int count) => _writer.Write((uint)count);
        internal void Doubles(params double[] values) { foreach (double value in values) _writer.Write(value); }
        internal void NullPointer() => _writer.Write(0u);
        internal void Pointer(int classId, Action<Body> fields)
        {
            _writer.Write(uint.MaxValue);
            _writer.Write((ushort)classId);
            _queue.Add(fields);
        }
        internal void PointerArray(params (int ClassId, Action<Body> Fields)[] items)
        {
            Count(items.Length);
            foreach (var (classId, fields) in items)
            {
                _writer.Write(uint.MaxValue);
                _writer.Write((ushort)classId);
                _queue.Add(fields);
            }
        }
        internal void Inline(int count, Action<Body, int> item)
        {
            Count(count);
            for (int i = 0; i < count; i++) item(this, i);
        }
    }

    private static class SyntheticFamilyFile
    {
        internal static void Write(string path, bool capEdge, long pathLineSource, long otherLineSource, long profileLineSource,
            long sweepProfileSketch = ProfileSketchId, long pathUser = SweepId, bool anchorMember = false,
            bool anchorInTable = false, bool picksAnchor = false, PathDefect defect = PathDefect.None, double profileOffset = 0, bool drawn = false,
            int sketchPlaneOn = 0, double? maxSegment = null, bool spline = false, long unplacedOwner = -1,
            long? laterUnplacedOwner = null, bool truncateSweep = false, double? laterProfileOffset = null)
        {
            byte[] schema = BuildSchema(defect == PathDefect.NoMemberTable);
            using var root = RootStorage.Create(path, OpenMcdf.Version.V4);
            using (var formats = root.CreateStorage("Formats").CreateStream("Latest"))
                formats.Write(PagedStreamCodec.Encode([], schema));
            var tags = new PartitionFraming.Tags((ushort)Ids.ContentMarker, (ushort)Ids.ContentKey, (ushort)Ids.SegmentMarker,
                (ushort)Ids.SegmentCheckback, (ushort)Ids.SignatureMarker);
            byte[] sweep = Sweep(sweepProfileSketch, profileOffset, maxSegment, unplacedOwner);
            var records = new List<(ulong Owner, ushort ClassTag, byte[] Payload)>
            {
                ((ulong)OwnerId, (ushort)Ids.Family, Family()),
                ((ulong)SketchPlaneId, (ushort)Ids.SketchPlane, SketchPlane(sketchPlaneOn)),
                ((ulong)Plane0, (ushort)Ids.ProfileRefPlane, PlaneRecord(Plane0, -1, MemberId)),
                ((ulong)Plane1, (ushort)Ids.ProfileRefPlane, PlaneRecord(Plane1, Plane0, MemberId)),
                ((ulong)Plane2, (ushort)Ids.ProfileRefPlane, PlaneRecord(Plane2, Plane0, MemberId)),
                ((ulong)ProfileSketchId, (ushort)Ids.Sketch,
                    Sketch(ProfileSketchId, capEdge, capEdge ? [ProfileCurveTag] : [], capEdge ? [profileLineSource] : [])),
                ((ulong)profileLineSource, (ushort)Ids.CurveElem, Line(profileLineSource, ProfileSketchId, ProfileCurveTag, [0, 0, 0], [1, 0, 0])),
                ((ulong)SweepId, (ushort)Ids.SweepElem, truncateSweep ? sweep[..^1] : sweep),
                ((ulong)PathId, (ushort)Ids.Path3d,
                    Path(pathUser, capEdge ? [0, 0, 0.5] : picksAnchor ? [0, 1, 0] : [0, 0, 0],
                        capEdge ? [1, 0, 0.5] : picksAnchor ? [1.5, 1, 0] : [1, 0, 0], anchorInTable, picksAnchor, defect)),
                ((ulong)MemberId, (ushort)Ids.CurveElem, capEdge
                    ? Member(ExtrusionId, EdgeTag, -1)
                    : Member(drawn ? MemberId : pathLineSource, 0, -1)),
                ((ulong)otherLineSource, (ushort)Ids.CurveElem, anchorMember
                    ? Line(otherLineSource, PathSketchId, 0, [0, 1, 0], [1.5, 1, 0])
                    : Line(otherLineSource, 62, 0, [3, 0, 0], [4, 0, 0], unplacedOwner: unplacedOwner)),
            };
            if (sketchPlaneOn == 1) records.Add(((ulong)ViewId, (ushort)Ids.DBViewPlan, View()));
            if (anchorMember)
                records.Add(((ulong)AnchorMemberId, (ushort)Ids.CurveElem, Member(otherLineSource, 0, -1)));
            if (!capEdge)
            {
                records.Add(((ulong)PathSketchId, (ushort)Ids.Sketch, Sketch(PathSketchId, false, [], [])));
                records.Add(((ulong)pathLineSource, (ushort)Ids.CurveElem, Line(pathLineSource, PathSketchId, 0, [0, 0, 0], [1, 0, 0])));
            }
            else
                records.Add(((ulong)ExtrusionId, (ushort)Ids.ExtrusionElem, Extrusion(spline)));
            var block = PartitionStreamEditorTests.MakeStandardBlock(8, keyed: false, records.ToArray());
            var partitions = root.CreateStorage("Partitions");
            using (var part = partitions.CreateStream("0"))
                part.Write(PartitionStreamEditorTests.BuildPartitionStream(8, tags, block));
            if (laterUnplacedOwner is not long later) return;
            // A second partition that holds the sweep and the other line again.
            var copies = PartitionStreamEditorTests.MakeStandardBlock(8, keyed: false,
            [
                ((ulong)SweepId, (ushort)Ids.SweepElem, Sweep(sweepProfileSketch, laterProfileOffset ?? profileOffset, maxSegment, later)),
                ((ulong)otherLineSource, (ushort)Ids.CurveElem, Line(otherLineSource, 62, 0, [3, 0, 0], [4, 0, 0], unplacedOwner: later)),
            ]);
            using (var part = partitions.CreateStream("1"))
                part.Write(PartitionStreamEditorTests.BuildPartitionStream(8, tags, copies));
        }

        /// <summary>A family with element 65 held by two partitions, each copy a material, a material cut short or a sweep.</summary>
        internal static void WriteCopies(string path, string first, string later)
        {
            using var root = RootStorage.Create(path, OpenMcdf.Version.V4);
            using (var formats = root.CreateStorage("Formats").CreateStream("Latest"))
                formats.Write(PagedStreamCodec.Encode([], BuildSchema()));
            var tags = new PartitionFraming.Tags((ushort)Ids.ContentMarker, (ushort)Ids.ContentKey, (ushort)Ids.SegmentMarker,
                (ushort)Ids.SegmentCheckback, (ushort)Ids.SignatureMarker);
            static byte[] Material(int fill) => Body.Root(b =>
            {
                b.NullPointer();
                b.NullPointer();
                b.Id(OwnerId);
                b.Id(-1);
                b.Bool(false);
                b.Int(fill);
            });
            static (ulong Owner, ushort ClassTag, byte[] Payload) Record(string copy) => copy switch
            {
                "sweep" => (65, (ushort)Ids.SweepElem, Sweep(ProfileSketchId)),
                "truncated" => (65, (ushort)Ids.MaterialElem, Material(2)[..^1]),
                _ => (65, (ushort)Ids.MaterialElem, Material(copy == "material" ? 0 : 1)),
            };
            var partitions = root.CreateStorage("Partitions");
            (ulong Owner, ushort ClassTag, byte[] Payload)[][] held =
                [[((ulong)OwnerId, (ushort)Ids.Family, Family()), Record(first)], [Record(later)]];
            for (int i = 0; i < held.Length; i++)
            {
                using var part = partitions.CreateStream(i.ToString(System.Globalization.CultureInfo.InvariantCulture));
                part.Write(PartitionStreamEditorTests.BuildPartitionStream(8, tags,
                    PartitionStreamEditorTests.MakeStandardBlock(8, keyed: false, held[i])));
            }
        }

        internal static void WriteBlend(string path, int thirdPlaneCopies)
        {
            byte[] schema = BuildSchema(thirdPlaneCopies: thirdPlaneCopies);
            using var root = RootStorage.Create(path, OpenMcdf.Version.V4);
            using (var formats = root.CreateStorage("Formats").CreateStream("Latest"))
                formats.Write(PagedStreamCodec.Encode([], schema));
            var tags = new PartitionFraming.Tags((ushort)Ids.ContentMarker, (ushort)Ids.ContentKey, (ushort)Ids.SegmentMarker,
                (ushort)Ids.SegmentCheckback, (ushort)Ids.SignatureMarker);
            const int pathLineSource = 61;
            var records = new List<(ulong Owner, ushort ClassTag, byte[] Payload)>
            {
                ((ulong)OwnerId, (ushort)Ids.Family, Family()),
                ((ulong)SketchPlaneId, (ushort)Ids.SketchPlane, SketchPlane(0)),
                ((ulong)Plane0, (ushort)Ids.ProfileRefPlane, PlaneRecord(Plane0, -1, MemberId, [0, 0, 0])),
                ((ulong)Plane1, (ushort)Ids.ProfileRefPlane, PlaneRecord(Plane1, -1, MemberId, [1, 0, 0])),
                ((ulong)PathSketchId, (ushort)Ids.Sketch, Sketch(PathSketchId, false, [], [])),
                ((ulong)pathLineSource, (ushort)Ids.CurveElem, Line(pathLineSource, PathSketchId, 0, [0, 0, 0], [1, 0, 0])),
                ((ulong)SweepId, (ushort)Ids.SweptBlendElem, SweptBlend(PathId, thirdPlaneCopies)),
                ((ulong)PathId, (ushort)Ids.Path3d, Path(SweepId, [0, 0, 0], [1, 0, 0], false, false)),
                ((ulong)MemberId, (ushort)Ids.CurveElem, Member(pathLineSource, 0, -1)),
            };
            var block = PartitionStreamEditorTests.MakeStandardBlock(8, keyed: false, records.ToArray());
            using (var part = root.CreateStorage("Partitions").CreateStream("0"))
                part.Write(PartitionStreamEditorTests.BuildPartitionStream(8, tags, block));
        }

        /// <summary>A blend of a unit square up to another, whose two sketches lie on one sketch plane.</summary>
        internal static void WriteStraightBlend(string path, bool flipped)
        {
            byte[] schema = BuildSchema();
            using var root = RootStorage.Create(path, OpenMcdf.Version.V4);
            using (var formats = root.CreateStorage("Formats").CreateStream("Latest"))
                formats.Write(PagedStreamCodec.Encode([], schema));
            var tags = new PartitionFraming.Tags((ushort)Ids.ContentMarker, (ushort)Ids.ContentKey, (ushort)Ids.SegmentMarker,
                (ushort)Ids.SegmentCheckback, (ushort)Ids.SignatureMarker);
            double[][] corners = [[0, 0, 0], [1, 0, 0], [1, 1, 0], [0, 1, 0]];
            var records = new List<(ulong Owner, ushort ClassTag, byte[] Payload)>
            {
                ((ulong)OwnerId, (ushort)Ids.Family, Family()),
                ((ulong)SketchPlaneId, (ushort)Ids.SketchPlane, SketchPlane(0, flipped)),
                ((ulong)Plane0, (ushort)Ids.ProfileRefPlane, PlaneRecord(Plane0, -1, -1)),
                ((ulong)SweepId, (ushort)Ids.BlendElem, Body.Root(b =>
                {
                    b.Pointer(Ids.ParamValueSetDouble, set => set.Inline(2, (s, i) =>
                    {
                        s.Double(i);
                        s.Id(i == 0 ? (long)BuiltInParameter.BLEND_START_PARAM : (long)BuiltInParameter.BLEND_END_PARAM);
                    }));
                    b.Pointer(Ids.CellList, cells => cells.PointerArray((Ids.GenSweepGStep, step =>
                    {
                        step.Inline(4, (s, i) =>
                        {
                            s.Int(i);
                            s.Int(13);
                            s.Int(i);
                            s.Int(i);
                        });
                        step.Count(0);
                    })));
                    b.Id(OwnerId);
                    b.Id(-1);
                    b.Bool(false);
                    b.Id(ProfileSketchId);
                    b.Id(PathSketchId);
                })),
            };
            foreach (var (sketch, first) in new[] { (ProfileSketchId, ProfileLineId), (PathSketchId, ProfileLineId + 4) })
            {
                long[] lines = [.. Enumerable.Range(first, 4).Select(id => (long)id)];
                records.Add(((ulong)sketch, (ushort)Ids.Sketch, Sketch(sketch, true, [0, 1, 2, 3], lines)));
                for (int i = 0; i < lines.Length; i++)
                    records.Add(((ulong)lines[i], (ushort)Ids.CurveElem,
                        Line(lines[i], sketch, i, corners[i], corners[(i + 1) % 4], nextLine: lines[(i + 1) % 4])));
            }
            var block = PartitionStreamEditorTests.MakeStandardBlock(8, keyed: false, records.ToArray());
            using var part = root.CreateStorage("Partitions").CreateStream("0");
            part.Write(PartitionStreamEditorTests.BuildPartitionStream(8, tags, block));
        }

        internal static void WriteRevolution(string path, bool withHistory)
        {
            byte[] schema = BuildSchema();
            using var root = RootStorage.Create(path, OpenMcdf.Version.V4);
            using (var formats = root.CreateStorage("Formats").CreateStream("Latest"))
                formats.Write(PagedStreamCodec.Encode([], schema));
            var tags = new PartitionFraming.Tags((ushort)Ids.ContentMarker, (ushort)Ids.ContentKey, (ushort)Ids.SegmentMarker,
                (ushort)Ids.SegmentCheckback, (ushort)Ids.SignatureMarker);
            long[] lines = [.. Enumerable.Range(ProfileLineId, 4).Select(id => (long)id)];
            double[][] corners = [[1, 0, 0], [2, 0, 0], [2, 1, 0], [1, 1, 0]];
            var records = new List<(ulong Owner, ushort ClassTag, byte[] Payload)>
            {
                ((ulong)OwnerId, (ushort)Ids.Family, Family()),
                ((ulong)SketchPlaneId, (ushort)Ids.SketchPlane, SketchPlane(0)),
                ((ulong)Plane0, (ushort)Ids.ProfileRefPlane, PlaneRecord(Plane0, -1, -1)),
                ((ulong)ProfileSketchId, (ushort)Ids.Sketch, Sketch(ProfileSketchId, true, [0, 1, 2, 3], lines, withHistory)),
                ((ulong)SweepId, (ushort)Ids.RevolutionElem, Body.Root(b =>
                {
                    b.Pointer(Ids.ParamValueSetDouble, set => set.Inline(2, (s, i) =>
                    {
                        s.Double(i == 0 ? 0 : Math.PI / 2);
                        s.Id(i == 0 ? (long)BuiltInParameter.REVOLUTION_START_ANGLE : (long)BuiltInParameter.REVOLUTION_END_ANGLE);
                    }));
                    b.NullPointer();
                    b.Id(OwnerId);
                    b.Id(-1);
                    b.Bool(false);
                    b.Id(ProfileSketchId);
                })),
            };
            for (int i = 0; i < lines.Length; i++)
            {
                int next = (i + 1) % lines.Length;
                records.Add(((ulong)lines[i], (ushort)Ids.CurveElem, Line(lines[i], ProfileSketchId, i, corners[i], corners[next], nextLine: lines[next])));
            }
            records.Add((ProfileLineId + 4, (ushort)Ids.CurveElem, Line(ProfileLineId + 4, ProfileSketchId, 4, [0, 0, 0], [0, 1, 0], axis: true)));
            var block = PartitionStreamEditorTests.MakeStandardBlock(8, keyed: false, records.ToArray());
            using var part = root.CreateStorage("Partitions").CreateStream("0");
            part.Write(PartitionStreamEditorTests.BuildPartitionStream(8, tags, block));
        }

        private static byte[] SweptBlend(int pathId, int thirdPlaneCopies) => Body.Root(b =>
        {
            b.NullPointer();
            b.Pointer(Ids.CellList, cells => cells.PointerArray((Ids.GenSweepGStep, step =>
            {
                step.Count(0);
                step.Count(0);
            })));
            b.Id(OwnerId);
            b.Id(-1);
            b.Bool(false);
            b.Count(2);
            Profile(b, Plane0, 70, thirdPlaneCopies);
            Profile(b, Plane1, 71, thirdPlaneCopies);
            b.Id(-1);
            b.Id(pathId);
        });

        private static void Profile(Body b, long plane, long symbol, int thirdPlaneCopies)
        {
            b.Double(0); b.Double(0); b.Double(0);
            b.Id(-1);
            b.Id(symbol);
            b.Id(plane);
            for (int i = 0; i < thirdPlaneCopies; i++) b.Id(-1);
            b.Id(-1);
            b.Bool(false);
        }

        private static byte[] Family() => Body.Root(b =>
        {
            b.NullPointer();
            b.NullPointer();
            b.Id(OwnerId);
            b.Id(-1);
            b.Bool(false);
            b.Pointer(Ids.FamilyTypeTable, t =>
            {
                t.Int(-1);
                t.Count(0);
            });
        });

        private static void PlaneBody(Body b) => b.Doubles(0, 0, 0, 1, 0, 0, 0, 1, 0);

        // sketchPlaneOn: 0 a reference plane, 1 the plane of a plan view, 2 the plane of something that is no view (a reference plane named
        // as a view plane).
        private static byte[] SketchPlane(int on, bool flipped = false) => Body.Root(b =>
        {
            b.NullPointer();
            b.NullPointer();
            b.Id(OwnerId);
            b.Id(-1);
            b.Bool(false);
            if (on == 0) b.Pointer(Ids.GeomOnPlaneRef, p => { p.Id(Plane0); p.Int(0); p.Int(-1); });
            else b.Pointer(Ids.OnDBViewPlaneRef, p => { p.Id(-1); p.Int(0); p.Int(-1); p.Id(on == 1 ? ViewId : Plane0); });
            b.Bool(flipped);
        });

        private static byte[] View() => Body.Root(b =>
        {
            b.NullPointer();
            b.NullPointer();
            b.Id(OwnerId);
            b.Id(-1);
            b.Bool(false);
        });

        private static byte[] PlaneRecord(int id, int master, int member, double[]? at = null)
        {
            double[] attachment = at ?? [0, 0, 0];
            return Body.Root(b =>
            {
                b.NullPointer();
                b.NullPointer();
                b.Id(OwnerId);
                b.Id(-1);
                b.Bool(false);
                b.Pointer(Ids.Plane, PlaneBody);
                b.Int(12);
                b.Bool(false);
                b.Doubles(attachment);
                b.Id(member);
                b.Id(master);
            });
        }

        private static byte[] Sketch(int id, bool withCurveNumbers, int[] tags, long[] lines, bool withTable = true) => Body.Root(b =>
        {
            b.NullPointer();
            b.Pointer(Ids.CellList, cells =>
            {
                if (withCurveNumbers)
                    cells.PointerArray((Ids.RegenSketchCurvesGStep, step =>
                    {
                        step.Inline(tags.Length, (s, i) =>
                        {
                            s.Int(tags[i]);
                            s.Int(1);
                            s.Int(i);
                            s.Int(-1);
                            s.Int(-1);
                            s.Int(-1);
                        });
                    }));
                else
                    cells.Count(0);
            });
            b.Id(OwnerId);
            b.Id(-1);
            b.Bool(false);
            b.Pointer(Ids.Plane, PlaneBody);
            b.Id(SketchPlaneId);
            if (withTable)
                b.Pointer(Ids.ElementIdIndexPairSet, set =>
                    set.Inline(lines.Length, (s, i) => { s.Id(lines[i]); s.Int(i); }));
            else
                b.NullPointer();
            b.Count(0);
        });

        private static byte[] Line(long source, long sketch, int tag, double[] start, double[] end, bool axis = false, long? nextLine = null, long unplacedOwner = -1) => Body.Root(b =>
        {
            b.NullPointer();
            b.Pointer(Ids.CellList, cells => cells.PointerArray(axis
                ? [(Ids.SketchMembership, m => m.Id(sketch)), (Ids.RevolutionCurveData, m => m.Bool(true))]
                : [(Ids.SketchMembership, m => m.Id(sketch))]));
            b.Id(OwnerId);
            b.Id(unplacedOwner);
            b.Bool(false);
            b.Pointer(Ids.CurveDriver, d =>
            {
                d.Pointer(Ids.GLine, g =>
                {
                    g.Int(tag);
                    g.Doubles(0, 1);
                    g.Doubles(start[0], start[1], start[2]);
                    g.Doubles(end[0] - start[0], end[1] - start[1], end[2] - start[2]);
                });
                d.Inline(nextLine.HasValue ? 1 : 0, (s, _) =>
                {
                    s.Inline(1, (e, _) => { e.Id(nextLine!.Value); e.Int(0); });
                    s.Int(1);
                });
            });
        });

        private static byte[] Member(long target, int geometryTag, int subTag) => Body.Root(b =>
        {
            b.NullPointer();
            b.Pointer(Ids.CellList, cells => cells.PointerArray(
                (Ids.Path3dMembership, m => m.Id(PathId)),
                (Ids.EdgeRefCurveData, e => { e.Id(target); e.Int(geometryTag); e.Int(subTag); })));
            b.Id(OwnerId);
            b.Id(-1);
            b.Bool(false);
            b.NullPointer();
        });

        private static byte[] Path(long user, double[] start, double[] end, bool anchorInTable, bool picksAnchor,
            PathDefect defect = PathDefect.None) => Body.Root(b =>
        {
            b.NullPointer();
            b.Pointer(Ids.CellList, cells => cells.PointerArray((Ids.Path3dGroupHelper, helper =>
            {
                if (defect == PathDefect.NoMemberTable) return;
                int entries = (anchorInTable ? 2 : 1) + (defect == PathDefect.RepeatedTag ? 2 : 0);
                helper.Pointer(Ids.ElementIdIndexPairSet, set => set.Inline(entries, (s, i) =>
                {
                    // The two entries after the members repeat a tag that no curve uses.
                    s.Id(i == 0 ? MemberId : AnchorMemberId);
                    s.Int(i < (anchorInTable ? 2 : 1) ? PathCurveTag + i : PathCurveTag + 5);
                }));
            })));
            b.Id(OwnerId);
            b.Id(-1);
            b.Bool(false);
            b.Id(user);
            b.PointerArray((Ids.CurveLoop, loop =>
            {
                loop.Bool(true);
                loop.PointerArray((Ids.GLine, g =>
                {
                    g.Int(defect == PathDefect.CurveTagOutsideTable ? PathCurveTag + 7 : picksAnchor ? PathCurveTag + 1 : PathCurveTag);
                    g.Doubles(0, 1);
                    g.Doubles(start[0], start[1], start[2]);
                    g.Doubles(end[0] - start[0], end[1] - start[1], end[2] - start[2]);
                }));
            }));
        });

        private static byte[] Sweep(long profileSketch, double profileOffset = 0, double? maxSegment = null, long unplacedOwner = -1) => Body.Root(b =>
        {
            b.NullPointer();
            b.Pointer(Ids.CellList, cells => cells.PointerArray((Ids.GenSweepGStep, step =>
            {
                step.Count(0);
                step.Count(0);
            })));
            b.Id(OwnerId);
            b.Id(unplacedOwner);
            b.Bool(false);
            b.Double(profileOffset); b.Double(0); b.Double(0);
            b.Id(profileSketch);
            b.Id(-1);
            b.Id(Plane0);
            b.Id(Plane1);
            b.Id(Plane2);
            b.Bool(false);
            b.Id(-1);
            b.Id(PathId);
            b.Bool(maxSegment != null);
            b.Double(maxSegment ?? 0);
        });

        private static byte[] Extrusion(bool spline) => Body.Root(b =>
        {
            b.Pointer(Ids.ParamValueSetDouble, set => set.Inline(2, (s, i) =>
            {
                s.Double(i == 0 ? 0 : 0.5);
                s.Id(i == 0 ? (long)BuiltInParameter.EXTRUSION_START_PARAM : (long)BuiltInParameter.EXTRUSION_END_PARAM);
            }));
            b.Pointer(Ids.CellList, cells => cells.PointerArray(
                (Ids.ElementExtrusionHelper, helper =>
                {
                    helper.Id(ProfileSketchId);
                    helper.PointerArray((Ids.CurveLoop, loop =>
                    {
                        loop.Bool(false);
                        loop.PointerArray((spline ? Ids.GHermiteSpline : Ids.GLine, g =>
                        {
                            g.Int(ProfileCurveTag);
                            g.Doubles(0, 1);
                            if (spline) return;
                            g.Doubles(0, 0, 0);
                            g.Doubles(1, 0, 0);
                        }));
                    }));
                }),
                (Ids.ExtrusionGStep, step =>
                {
                    step.Count(0);
                    step.Inline(1, (s, _) =>
                    {
                        s.Int(EdgeTag);
                        s.Int(1);
                        s.Int(ProfileCurveTag);
                        s.Int(0);
                        s.Int(-1);
                    });
                })));
            b.Id(OwnerId);
            b.Id(-1);
            b.Bool(false);
            b.Bool(false);
        });
    }
}
