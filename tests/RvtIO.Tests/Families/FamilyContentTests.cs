using RvtIO.Families;
using RvtIO.Meshes;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

public sealed class FamilyContentTests
{
    [Theory]
    // class, form, geometry, void, shown in Fine, hidden by the saved type, kind, gap
    [InlineData("ExtrusionElem", true, true, false, true, false, "Shown", null)]
    [InlineData("SWall", false, true, false, true, false, "Excluded", null)]
    [InlineData("Floor", false, true, false, true, false, "Excluded", null)]
    [InlineData("RefPlane", false, false, false, true, false, "Excluded", null)]
    [InlineData("Opening", false, true, false, true, false, "Excluded", null)]
    [InlineData("CurveElem", false, true, false, true, false, "Excluded", null)]
    [InlineData("NonPlanarSketch", false, true, false, true, false, "Excluded", null)]
    [InlineData("FamilySymbol", false, true, false, true, false, "Excluded", null)]
    // Constraints, dimensions, work planes, styles and parameters are no part of the shape, read or not.
    [InlineData("Alignment", false, true, false, null, null, "Excluded", null)]
    [InlineData("LinearDimString", false, true, false, null, null, "Excluded", null)]
    [InlineData("SketchPlane", false, true, false, null, null, "Excluded", null)]
    [InlineData("SketchGrid", false, true, false, null, null, "Excluded", null)]
    [InlineData("GStyleElem", false, true, false, null, null, "Excluded", null)]
    [InlineData("DimensionStyle", false, true, false, null, null, "Excluded", null)]
    [InlineData("ParamElemFamily", false, true, false, null, null, "Excluded", null)]
    // A void is never shown: the shape it cuts is the geometry of the combination.
    [InlineData("ExtrusionElem", true, true, true, true, false, "Excluded", null)]
    [InlineData("ExtrusionElem", true, true, false, false, false, "Excluded", null)]
    [InlineData("ExtrusionElem", true, true, false, true, true, "Hidden", null)]
    [InlineData("ExtrusionElem", true, true, false, null, false, "Gap", "visibility")]
    [InlineData("ExtrusionElem", true, true, false, true, null, "Gap", "visibility")]
    [InlineData("FamilyInstance", true, false, false, true, false, "Gap", "missing-geometry")]
    [InlineData("SomethingElse", false, true, false, true, false, "Gap", "unknown-geometry")]
    // An imported drawing is geometry of the family, shown or hidden as its settings say; the drawing it places is a type.
    [InlineData("ImportInstance", false, true, false, true, false, "Shown", null)]
    [InlineData("ImportInstance", false, true, false, true, true, "Hidden", null)]
    [InlineData("MasterImportSymbol", false, true, false, null, null, "Excluded", null)]
    // Model text likewise.
    [InlineData("Text3dElem", false, true, false, true, false, "Shown", null)]
    [InlineData("Text3dElem", false, true, false, false, false, "Excluded", null)]
    [InlineData("Text3dElem", false, true, false, true, true, "Hidden", null)]
    [InlineData("Text3dElem", false, false, false, true, false, "Gap", "missing-geometry")]
    public void ContentIsClassified(string className, bool isForm, bool hasGeometry, bool cutting, bool? shownInFine,
        bool? hidden, string kind, string? gap)
    {
        var facts = new FamilyElementFacts(1, className, isForm, hasGeometry, cutting, shownInFine, hidden);

        Assert.Equal((Enum.Parse<FamilyContentKind>(kind), gap), FamilyContent.Classify(facts));
    }

    [Fact]
    public void ANestedInstanceThatViewsAloneDrawIsNoPartOfTheShape()
    {
        var facts = new FamilyElementFacts(1, "FamilyInstance", true, false, false, true, false, DrawnInViewsOnly: true);

        Assert.Equal((FamilyContentKind.Excluded, (string?)null), FamilyContent.Classify(facts));
    }

    [Fact]
    public void AnInstanceOfAFamilyThatDrawsNothingIsNoPartOfTheShape()
    {
        var facts = new FamilyElementFacts(1, "FamilyInstance", true, false, false, true, false, DrawsNothing: true);

        Assert.Equal((FamilyContentKind.Excluded, (string?)null), FamilyContent.Classify(facts));
    }

    [Theory]
    // class, form, void, shown in Fine, combination member, a computed combination holds it as a void, no type draws it
    [InlineData("SweepElem", true, false, false, false, false, true)]
    [InlineData("SweepElem", true, true, true, false, false, true)]
    [InlineData("SweepElem", true, false, true, false, false, false)]
    [InlineData("ExtrusionElem", true, false, null, false, false, false)]
    // The combination it is a member of may draw what it is. A solid member off at Fine leaves its combination off with it,
    // while a void off at Fine still cuts a combination that is computed. The voids of one that is not are in no type.
    [InlineData("ExtrusionElem", true, false, true, true, false, false)]
    [InlineData("ExtrusionElem", true, false, false, true, false, true)]
    [InlineData("ExtrusionElem", true, true, false, true, true, false)]
    [InlineData("ExtrusionElem", true, true, false, true, false, true)]
    [InlineData("CurveElem", false, false, false, false, false, false)]
    public void FormsNoTypeDrawsAreTold(string className, bool isForm, bool cutting, bool? shownInFine, bool member, bool cuts,
        bool undrawn)
    {
        var facts = new FamilyElementFacts(1, className, isForm, true, cutting, shownInFine, false, member);

        Assert.Equal(undrawn, FamilyContent.IsUndrawnForm(facts, cuts));
    }

    [Fact]
    public void AnElementThatOnlyPlacesFormsOfTheFamilyAddsNothing()
    {
        // A model group holds the geometry of its members again.
        var facts = new FamilyElementFacts(1, "ElementGroup", false, true, false, true, false, PlacesOwnFormsOnly: true);

        Assert.Equal((FamilyContentKind.Excluded, (string?)null), FamilyContent.Classify(facts));
    }

    [Fact]
    public void OnlyPlacedFormsCountAsDrawnElsewhere()
    {
        var body = new GeometryData { ExactMappedInstances = [new GeoInstance { SymbolId = 2 }, new GeoInstance { SymbolId = 3 }] };

        Assert.True(FamilyRules.PlacesOnlyForms(1, body, id => id is 2 or 3));
        // A placed type is drawn by nothing else, so an element that places one keeps its own geometry.
        Assert.False(FamilyRules.PlacesOnlyForms(1, body, id => id == 2));
        Assert.False(FamilyRules.PlacesOnlyForms(2, body, id => id is 2 or 3));
        Assert.False(FamilyRules.PlacesOnlyForms(1, new GeometryData(), _ => true));
    }

    [Theory]
    // combination member, member shown always, a cut step of its own, kind, gap
    [InlineData(true, false, false, "Excluded", null)]
    [InlineData(true, true, false, "Gap", "visibility")]
    // The recorded faces of an extrusion, a blend, a sweep and a nested instance include such a cut: nothing is missing.
    [InlineData(false, false, true, "Shown", null)]
    [InlineData(false, false, true, "Shown", null, "BlendElem")]
    [InlineData(false, false, true, "Shown", null, "SweepElem")]
    [InlineData(false, false, true, "Shown", null, "FamilyInstance")]
    // Whether those of another element do is not established: they are shown and the scene is incomplete.
    [InlineData(false, false, true, "Shown", "void", "RevolutionElem")]
    [InlineData(false, false, true, "Shown", "void", "FormElem")]
    public void FormsInCombinationsAndFormsCutByAStepAreClassified(bool member, bool alwaysVisible, bool ownCut, string kind,
        string? gap, string className = "ExtrusionElem")
    {
        var facts = new FamilyElementFacts(1, className, true, true, false, true, false, member, alwaysVisible, ownCut);

        Assert.Equal((Enum.Parse<FamilyContentKind>(kind), gap), FamilyContent.Classify(facts));
    }

    // A body the symbol gives, placed or clipped to the box of the element, does not have the element's own cut.
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    public void ACutElementDrawnWithoutItsOwnFacesLeavesTheShapeIncomplete(bool placed, bool clipped, bool incomplete)
    {
        var body = new GeometryData
        {
            ExactMappedInstances = placed ? [new GeoInstance { SymbolId = 2 }] : null, PlacedSymbolClipped = clipped,
        };
        var info = new RevitFileInfo { Elements = [new Element { Id = 1, Geometry = body }] };
        var family = new FamilyData
        {
            Elements = [new FamilyElementFacts(1, "FamilyInstance", true, true, false, true, false, CutByOwnStep: true)],
        };

        var gaps = ElementMeshes.FamilyElements(info, family).Gaps;

        Assert.Equal(incomplete ? ["void"] : [], gaps);
    }

    // A combination the file stores no faces for is shown as nothing where its voids cut its solid away whole, and a gap otherwise, as
    // where the void around the solid does not cut it.
    [Theory]
    [InlineData(-1, 3, false, true)]
    [InlineData(-1, 3, true, false)]
    [InlineData(1, 3, false, false)]
    [InlineData(5, 8, false, false)]
    public void ACombinationCutAwayWholeIsShownAsNothing(double voidFrom, double voidTo, bool spared, bool shownAsNothing)
    {
        var info = new RevitFileInfo
        {
            Elements =
            [
                new Element { Id = 10 },
                new Element { Id = 11, Geometry = new GeometryData { Faces = CutterWorld.Box(0, 0, 0, 2, 2, 2) } },
                new Element { Id = 12, Geometry = new GeometryData { Faces = CutterWorld.Box(voidFrom, -1, -1, voidTo, 3, 3) } },
            ],
        };
        var family = new FamilyData
        {
            Elements =
            [
                new FamilyElementFacts(10, "FamilyGeomCombination", true, false, false, true, false, Members: [11, 12],
                    Spared: spared ? [(11, 12)] : []),
                new FamilyElementFacts(11, "ExtrusionElem", true, true, false, true, false, CombinationMember: true),
                new FamilyElementFacts(12, "ExtrusionElem", true, true, true, true, false, CombinationMember: true),
            ],
        };

        var (listed, _, gaps) = ElementMeshes.FamilyElements(info, family);

        Assert.Equal(shownAsNothing ? [] : ["missing-geometry"], gaps);
        Assert.Equal(shownAsNothing ? [10] : [], listed.Select(item => item.Element.Id));
        if (shownAsNothing) Assert.Empty(ElementMeshes.WholeFaces(listed[0].Body)!);
    }

    [SkippableFact]
    public void NoOwnElementWithGeometryIsDroppedSilently()
    {
        foreach (string path in FamilyFiles.All())
        {
            var document = RvtDocument.Open(path, new() { R22Layout = true });
            var meshes = ElementMeshes.Extract(document);
            var family = Assert.IsType<FamilyData>(document.RawData.Family);
            var facts = family.Elements.ToDictionary(item => item.ElementId);
            var listed = meshes.Elements.Select(mesh => mesh.ElementId).ToHashSet();
            foreach (var element in document.RawData.Elements)
            {
                // A record outside an exact element table is a leftover, not an element.
                if (element.SerializedFamilyId != document.FamilyOwnerId || !HasFaces(element)
                    || document.RawData.ElemTableIsExact && element.IsDiscovered) continue;
                Assert.True(facts.TryGetValue(element.Id, out var own), $"{path}: element {element.Id} has no facts");
                var (kind, gap) = FamilyContent.Classify(own);
                if (gap != null) Assert.Contains(gap, meshes.FamilyGaps);
                else Assert.NotEqual(FamilyContentKind.Gap, kind);
                if (kind is FamilyContentKind.Shown or FamilyContentKind.Hidden) Assert.Contains(element.Id, listed);
            }
            Assert.All(meshes.Elements, mesh => Assert.True(facts.ContainsKey(mesh.ElementId),
                $"{path}: element {mesh.ElementId} is not of the family itself"));
        }
    }

    private static bool HasFaces(Element element) => element.Geometry is { Faces.Count: > 0 };
}
