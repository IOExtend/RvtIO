using RvtIO.Families;
using RvtIO.Meshes;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests.Families;

public class FamilyRelationReaderTests
{
    private static SchemaDocument Schema(string name, params string[] fields)
    {
        var schema = new SchemaDocument();
        schema.Classes.Add(new(1, name, 0, 1,
            [.. fields.Select(field => new SchemaField(field, 0, 0, 0, null, null, null, null))], []));
        return schema;
    }

    // A field another version names otherwise would not be read, and nothing would say so: no association is read, say.
    [Fact]
    public void AClassWithoutAFieldTheReaderNeedsIsNotRead() =>
        Assert.Equal("ParamIdPair.m_elemPropId",
            FamilyRelationReader.MissingField(Schema("ParamIdPair", "m_famParamId", "m_renamed")));

    [Theory]
    [InlineData("m_int")]
    [InlineData("m_int64")]
    public void EitherNameOfThePairNumberIsEnough(string number) =>
        Assert.Null(FamilyRelationReader.MissingField(Schema("ElementIdIntPair", "m_elementId", number)));

    [Fact]
    public void AClassTheSchemaLacksIsNotMissed() => Assert.Null(FamilyRelationReader.MissingField(Schema("Other", "m_a")));

    // The copies of a material record can differ in a fill pattern, which no face depends on; any other record that differs, or
    // one that does not walk exactly, is still refused.
    [Theory]
    [InlineData("MaterialElem", true, true, true)]
    [InlineData("MaterialElem", false, true, false)]
    [InlineData("MaterialElem", true, false, false)]
    [InlineData("LinearDimString", true, true, false)]
    [InlineData("RefPlane", true, true, false)]
    public void OnlyAMaterialWhoseCopiesDifferIsLeftUnread(string className, bool exact, bool differing, bool left) =>
        Assert.Equal(left, FamilyRelationReader.LeftUnread(className, exact, differing));

    // The offsets of an extrusion run along the normal of its sketch, turned about by a flipped sketch plane, and, for an
    // extrusion that keeps to the normal of its sketch plane, by a plane that faces against the sketch.
    [Theory]
    [InlineData(false, null, 1)]
    [InlineData(true, null, -1)]
    [InlineData(false, 1.0, 1)]
    [InlineData(false, -1.0, -1)]
    [InlineData(true, 1.0, -1)]
    [InlineData(true, -1.0, 1)]
    public void AnExtrusionGoesTheWayItsSketchPlaneSetsIt(bool flipped, double? facing, double way) =>
        Assert.Equal(way, FamilyRelationReader.ExtrusionWay([0, 0, 1], flipped, facing is double z ? [0, 0, z] : null)![2]);

    [Fact]
    public void ASketchPlaneThatFacesAcrossItsSketchGivesNoWay() =>
        Assert.Null(FamilyRelationReader.ExtrusionWay([0, 0, 1], false, [0, 1, 0]));

    // Families with extrusions that keep to the normal of their sketch plane: in the first the plane is flat and faces down,
    // in the second it stands upright, where the third column of its frame says which way it faces and the third row the other.
    // An extrusion built to the wrong side does not give the stored faces of the saved type, and no type is computed.
    [SkippableTheory]
    [InlineData("families/extrusion-on-turned-plane.rfa")]
    [InlineData("families/extrusion-on-upright-plane.rfa")]
    public void TheExtrusionsOfAFileGoTheWayTheirSketchPlanesFace(string file)
    {
        var document = RvtDocument.Open(TestFiles.FindRelative(file), new RvtReaderOptions { R22Layout = true });

        Assert.All(Enumerable.Range(0, document.RawData.Family!.Types!.Types.Count),
            index => Assert.Null(ElementMeshes.ComputeFamilyType(document, index).Refusal));
    }

    // The fixture has a linear array whose count a parameter gives. The file stores as many groups in it as that parameter
    // gives in the saved type, the original first, and the dimensions that keep them equally spaced, which name the groups in
    // their order.
    [SkippableFact]
    public void TheArrayOfAFileIsReadWithItsGroupsAndTheDimensionsThatSpaceThem()
    {
        var document = RvtDocument.Open(TestFiles.FindRelative("families/array-data-only-types.rfa"), new RvtReaderOptions { R22Layout = true });
        var family = document.RawData.Family!;
        var records = family.Records!;

        var array = Assert.Single(records.Arrays);
        var label = Assert.Single(records.Referrers, referrer => referrer.Field == "BaseArray.m_labelId");
        Assert.Equal((array.Id, (long?)label.TargetId), (label.RecordId, array.CountParameterId));
        Assert.Equal(ElementMeshes.ValuesOf(family.Types!.Types[family.Types.CurrentIndex])[label.TargetId], array.Groups.Count);
        Assert.NotEmpty(array.DimensionIds);
        Assert.All(array.DimensionIds, id =>
        {
            var spacing = Assert.Single(records.Dimensions, dimension => dimension.Id == id);
            Assert.True(spacing.SpacesArray);
            Assert.Equal(array.Groups, spacing.References.Select(reference => reference.ElementId));
        });
    }

    // An element index of a sketch constraint follows four objects of the sketch and its absorbed curves, and counts only
    // the filled places among the curves: a curve removed from a sketch leaves its place empty.
    [Theory]
    [InlineData(11, 20)]
    [InlineData(14, 23)]
    [InlineData(16, 25)]
    [InlineData(10, null)]
    [InlineData(17, null)]
    public void AConstraintIndexPassesTheEmptyPlacesOfTheCurves(long element, int? curve) =>
        Assert.Equal(curve, FamilyRelationReader.ConstrainedCurve(element, 7, [20, 21, 22, null, null, 23, 24, 25]));

    [Theory]
    [InlineData(3, 9, 15)]
    [InlineData(5, 11, 15)]
    [InlineData(5, 8, null)]
    [InlineData(2, 5, null)]
    public void AConstraintIndexFollowsTheAbsorbedCurvesHoweverManyTheCurvesAre(long absorbed, long element, int? curve) =>
        Assert.Equal(curve, FamilyRelationReader.ConstrainedCurve(element, absorbed, [13, 14, 15]));

    // A face tag of a revolution that a combination keeps names the profile curve whose turned surface carries its corners: the
    // curve is the one a corner lies on, a line or an arc, within the span it is drawn over.
    private static FamilySketchLine Straight() => new(1, 9, true, [1, 0, 0], [3, 0, 0]);

    private static FamilySketchLine Quarter() => new(2, 9, false, [3, 0, 0], [0, 3, 0],
        new FamilyArc([0, 0, 0], [1, 0, 0], [0, 1, 0], 3, 0, Math.PI / 2));

    [Theory]
    [InlineData(2, 0, 0, true)]
    [InlineData(1, 0, 0, true)]
    [InlineData(3, 0, 0, true)]
    [InlineData(3.5, 0, 0, false)]
    [InlineData(2, 0.001, 0, false)]
    [InlineData(2, 0, 0.001, false)]
    public void ACornerIsOnAStraightLineWhereItLiesBetweenItsEnds(double x, double y, double z, bool on) =>
        Assert.Equal(on, FamilyRelationReader.OnCurve(Straight(), [x, y, z]));

    [Theory]
    [InlineData(3, 0, 0, true)]
    [InlineData(0, 3, 0, true)]
    [InlineData(2.1213203435596424, 2.1213203435596424, 0, true)]
    [InlineData(-2.1213203435596424, 2.1213203435596424, 0, false)]
    [InlineData(2.1213203435596424, 2.1213203435596424, 0.001, false)]
    [InlineData(2, 2, 0, false)]
    public void ACornerIsOnAnArcWhereItLiesOnTheCircleWithinTheAngleItIsDrawnOver(double x, double y, double z, bool on) =>
        Assert.Equal(on, FamilyRelationReader.OnCurve(Quarter(), [x, y, z]));

    [Theory]
    [InlineData(double.NaN, Math.PI / 2, 3)]
    [InlineData(0, double.NaN, 3)]
    [InlineData(0, double.PositiveInfinity, 3)]
    [InlineData(0, Math.PI / 2, double.NaN)]
    [InlineData(0, Math.PI / 2, double.PositiveInfinity)]
    [InlineData(0, Math.PI / 2, 0)]
    public void MalformedArcsDoNotMatchACorner(double start, double end, double radius)
    {
        var line = Quarter();
        var malformed = line with { Arc = line.Arc! with { StartAngle = start, EndAngle = end, Radius = radius } };

        Assert.False(FamilyRelationReader.OnCurve(malformed, radius == 0 ? [0, 0, 0] : [3, 0, 0]));
    }

    [Theory]
    [InlineData(true, true, 0, true)]
    [InlineData(false, true, 0, false)]
    [InlineData(true, false, 0, false)]
    [InlineData(true, true, 1, false)]
    public void AnAngularDimensionReadsItsSectorFromTheQueuedArc(bool sectorSet, bool originSet, int arcSlot, bool read)
    {
        var walk = new WideBlockWalker.Walk();
        walk.Queue.Add(12);
        walk.Captures.Add(new("AngularDim.m_sectorHasBeenSet", WideBlockWalker.CaptureKind.Integer, sectorSet ? 1 : 0, 0, null, true, -1, "", ""));
        walk.Captures.Add(new("AngularDim.m_originIsSet", WideBlockWalker.CaptureKind.Integer, originSet ? 1 : 0, 0, null, true, -1, "", ""));
        walk.Captures.Add(new("AngularDim.m_pDimArc", WideBlockWalker.CaptureKind.PointerClass, 12, 0, null, true, -1, "", "", QueuePosition: arcSlot));
        void Real(string key, double value, int slot) => walk.Captures.Add(new(key, WideBlockWalker.CaptureKind.Real, 0, value, null, slot < 0, slot, "", ""));
        for (int i = 0; i < 3; i++)
        {
            Real($"AngularDim.m_origin@{i}", i + 1, -1);
            Real($"Dimension.m_planeNormal@{i}", i == 2 ? 1 : 0, -1);
            Real($"GArc.m_center@{i}", i + 2, 0);
        }
        Real("GArc.m_radius", 2, 0);

        var sector = new FamilyRelationReader.Record(1, "AngularDim", null!, walk).ReadSector();
        if (!read) { Assert.Null(sector); return; }
        Assert.NotNull(sector);
        Assert.Equal([1, 2, 3], sector.Origin);
        Assert.Equal([2, 3, 4], sector.Centre);
        Assert.Equal([0, 0, 1], sector.Normal);
        Assert.Equal(2, sector.Radius);
    }

    [Fact]
    public void ARevolutionFaceTagNamesOnlyTheCurveThatCarriesAllItsCorners()
    {
        var side = new FamilySketchLine(1, 9, true, [-2, 0, 0], [-2, 0, 1]);
        var cap = new FamilySketchLine(2, 9, true, [0, 0, 0], [-2, 0, 0]);
        double[][] corners = [[2, 0, 0], [0, 2, 0], [0, 2, 1], [2, 0, 1]];
        int? Curve(double[][] points, params FamilySketchLine[] profile) =>
            FamilyRelationReader.TurnedProfileCurve(points, profile, [0, 0, 0], [0, 0, 1], [1, 0, 0]);

        Assert.Equal(side.Id, Curve(corners, cap, side));
        Assert.Null(Curve(corners, cap, side, side with { Id = 3 }));
        Assert.Null(Curve([.. corners, [1, 0, 0.5]], cap, side));
    }

    [Fact]
    public void ACornerIsOnNoEllipseOrPointOfTheReader()
    {
        var ellipse = new FamilySketchLine(3, 9, false, [3, 0, 0], [3, 0, 0],
            Ellipse: new FamilyEllipse([0, 0, 0], [1, 0, 0], [0, 1, 0], 3, 2, 0, 2 * Math.PI));

        Assert.False(FamilyRelationReader.OnCurve(ellipse, [3, 0, 0]));
        Assert.False(FamilyRelationReader.OnCurve(new FamilySketchLine(4, 9, false, [0, 0, 0], [0, 0, 0]), [0, 0, 0]));
    }
}
