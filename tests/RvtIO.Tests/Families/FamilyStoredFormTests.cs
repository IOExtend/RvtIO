using RvtIO.Families;
using RvtIO.Meshes;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>A form whose shape is not built from its sketch is kept as the file stores it: its places stay variables of the model,
/// and only a type that leaves all of them, and the parameters that show it or give it its material, as saved draws it.</summary>
public class FamilyStoredFormTests
{
    private const int Form = 53, FormSketch = 45, Bent = 48, Sweep = SyntheticSweep.Sweep, BentSide = 73;
    private const long Width = 100, Finish = 108;

    // The leaf and a second extrusion beside it, one of whose sides is no straight line: nothing the width moves reaches it.
    private static FamilyRecords TwoForms(Func<FamilyRecords, FamilyRecords>? change = null)
    {
        var leaf = SyntheticFamily.Leaf();
        FamilySketchLine[] lines =
        [
            new(46, FormSketch, true, [5, 0, 0], [6, 0, 0]), new(47, FormSketch, true, [6, 0, 0], [6, 1, 0]),
            new(Bent, FormSketch, false, [6, 1, 0], [5, 1, 0]), new(49, FormSketch, true, [5, 1, 0], [5, 0, 0]),
        ];
        var records = leaf with
        {
            Lines = [.. leaf.Lines, .. lines],
            Joints = [.. leaf.Joints, new(46, 1, 47, 0), new(47, 1, 48, 0), new(48, 1, 49, 0), new(49, 1, 46, 0)],
            Constraints = [.. leaf.Constraints, new(FormSketch, "VarSketchPPConstrObj")],
            Extrusions = [.. leaf.Extrusions, leaf.Extrusions[0] with
            {
                Id = Form, SketchId = FormSketch, Start = 0, End = 1,
                ProfileCurves = new Dictionary<int, FamilyProfileCurve>
                {
                    [0] = new(46, false), [1] = new(47, false), [2] = new(Bent, false), [3] = new(49, false),
                },
            }],
            Referrers = [.. leaf.Referrers,
                new(Form, "ExtrusionElem", "ExtrusionElemExtrusionHelper.ExtrusionHelper.m_sketchId", FormSketch),
                new(FormSketch, "VarSketch", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", 46)],
        };
        return change == null ? records : change(records);
    }

    private static FamilyModel Built(FamilyRecords records)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.Null(refusal);
        return model!;
    }

    private static void AssertRefused(FamilyRecords records) => Assert.Null(FamilyModelBuilder.Build(records).Model);

    [Fact]
    public void AFormWhoseSideIsNotStraightIsKeptWithItsPlaces()
    {
        var model = Built(TwoForms());

        Assert.Equal([Form], model.Stored.Keys);
        Assert.Equal([Form], model.Frozen.Keys);
        Assert.Equal([SyntheticFamily.Extrusion], model.Extrusions.Select(form => form.ElementId));
        var kept = model.Stored[Form];
        Assert.Equal(new RvtFamilyRefusal("unsupported-construct", "curve 48"), kept.Why);
        Assert.Equal([0, 1, 5, 6], kept.Variables.Select(variable => model.Variables[variable].Stored).Distinct().Order());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AKeptFormOfCoincidentFacesEnclosesNoVolume(bool reversed)
    {
        GeoFace Face(double[] normal, params double[][] corners) => new(corners[0], normal) { OuterVertices = [.. corners] };
        double[] a = [0, 0, 0], b = [1, 1, 2], c = [1, 3, 1];
        GeoFace[] stored = reversed
            ? [Face([1, 0, 0], a, c, b), Face([-1, 0, 0], c, a, b)]
            : [Face([-1, 0, 0], a, b, c), Face([1, 0, 0], b, a, c)];

        Assert.Null(FamilyCombine.Outward(stored));
    }

    [Fact]
    public void AKeptFormOfFourFacesEnclosesItsVolume()
    {
        GeoFace Face(double[] normal, params double[][] corners) => new(corners[0], normal) { OuterVertices = [.. corners] };
        double[] a = [0, 0, 0], b = [1, 1, 2], c = [1, 3, 1], d = [0, 0, 1];
        GeoFace[] stored =
        [
            Face([-1, 0, 0], a, b, c), Face([1, 0, 0], a, c, d),
            Face([-1, 0, 0], a, d, b), Face([1, 0, 0], b, d, c),
        ];

        var outward = FamilyCombine.Outward(stored);

        Assert.NotNull(outward);
        Assert.Equal(1.0 / 3, ClosedSolid.Volume(outward!), 9);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(6)]
    public void AKeptFormMustEncloseVolume(int faceCount)
    {
        var records = TwoForms();
        var model = Built(records);
        var positions = model.Variables.Select(variable => variable.Stored).ToArray();
        var leaf = new GeometryData();
        leaf.Faces.AddRange(FamilyExtrusionBuilder.Faces(Assert.Single(model.Extrusions), positions, _ => 0));
        GeoFace Face(double[] normal, params double[][] corners) => new(corners[0], normal) { OuterVertices = [.. corners] };
        double[] a = [5, 0, 0], b = [6, 0, 0], c = [6, 1, 0], d = [5, 1, 0];
        double[] e = [5, 0, 1], f = [6, 0, 1], g = [6, 1, 1], h = [5, 1, 1];
        var stored = new GeometryData();
        stored.Faces.Add(Face([0, 0, -1], a, d, c, b));
        if (faceCount == 2)
            stored.Faces.Add(Face([0, 0, 1], a, b, c, d));
        else if (faceCount == 6)
            stored.Faces.AddRange([Face([0, 0, 1], e, f, g, h), Face([0, -1, 0], a, b, f, e),
                Face([1, 0, 0], b, c, g, f), Face([0, 1, 0], c, d, h, g), Face([-1, 0, 0], d, a, e, h)]);
        var types = FamilyCombinationTests.CutTypes(1, (3, 1));
        var info = new RevitFileInfo { FamilyOwnerId = 5, IsStandaloneFamily = true };
        info.Elements.Add(new Element { Id = SyntheticFamily.Extrusion, UniqueId = "leaf", Geometry = leaf });
        info.Elements.Add(new Element { Id = Form, UniqueId = "kept", Geometry = stored });
        info.Family = new FamilyData
        {
            Elements = [new(SyntheticFamily.Extrusion, "ExtrusionElem", true, true, false, true, false),
                new(Form, "ExtrusionElem", true, true, false, true, false)],
            ElementRecordsRead = true, Records = records, Types = types,
        };

        var result = ElementMeshes.ComputeFamilyType(RvtDocument.FromInfo(info), 1);
        if (faceCount == 6)
        {
            Assert.Null(result.Refusal);
            Assert.Equal(3, FamilyCombinationTests.Highest(Assert.Single(result.Elements!, element => element.ElementId == SyntheticFamily.Extrusion)), 9);
            var kept = Assert.Single(result.Elements!, element => element.ElementId == Form);
            Assert.Equal(1, ClosedSolid.Volume(kept.Meshes, 1e-8), 9);
        }
        else
        {
            Assert.Null(result.Elements);
            Assert.Equal(new RvtFamilyRefusal("saved-state-mismatch", $"element {Form}"), result.Refusal);
        }
    }

    [Theory]
    [InlineData("parameter")]
    [InlineData("cut")]
    [InlineData("dimensioned face")]
    [InlineData("blend")]
    public void AFormThatCannotBeKeptStaysRefused(string what) => AssertRefused(TwoForms(records => what switch
    {
        // A parameter that gives the form something but whether it is shown and its material.
        "parameter" => records with { Associations = [.. records.Associations, new(Form, 1, Width)] },
        "cut" => records with { CutForms = new Dictionary<int, IReadOnlyList<int>> { [Form] = [99] } },
        "dimensioned face" => records with { Dimensions = [.. records.Dimensions, SyntheticFamily.Alignment(95, 2, (8, 0, -1), (Form, 0, -1))] },
        _ => records with
        {
            Extrusions = [records.Extrusions[0], records.Extrusions[1] with { Blend = SyntheticFamily.Blend().Extrusions[0].Blend }],
        },
    }));

    // The leaf and the kept form with a side that is an arc, which a radius holds at the value of a parameter.
    private const long Rounding = 150;

    private static FamilyRecords WithRound(Func<FamilyRecords, FamilyRecords>? change = null)
    {
        var records = TwoForms().WithLine(49, line => line with
        {
            IsStraight = false, Arc = new([5, 0.5, 0], [1, 0, 0], [0, 1, 0], 0.5, Math.PI / 2, 3 * Math.PI / 2),
        });
        return change == null ? records : change(records);
    }

    [Fact]
    public void ATypeThatGivesAnArcOfAKeptFormAnotherRadiusIsNotDrawnAsStored()
    {
        var model = Built(WithRound(records => records with { RadialDimensions = [new(96, new(49, 0, -1), Rounding, 0.5, 12, 0, false, 0)] }));
        FamilySolution Solved(double radius) =>
            FamilySolver.Solve(model, new Dictionary<long, double> { [Width] = 3, [101] = 2, [Rounding] = radius }, keepStored: true);
        bool Stays(FamilySolution solution) => solution.Refusal == null
            && model.Stored[Form].Variables.All(variable => Math.Abs(solution.Positions![variable] - model.Variables[variable].Stored) < 1e-9);

        Assert.True(Stays(Solved(0.5)));
        Assert.False(Stays(Solved(0.9)));
    }

    // What an arc of a kept form is aligned to may move it, so the alignment is not passed over.
    [Fact]
    public void AnAlignedArcOfAKeptFormStaysRefused()
    {
        const int reference = 200, sketch = 201;
        FamilyRecords Aligned(params FamilyArcAlignment[] alignments) => WithRound(records => records with
        {
            Lines = [.. records.Lines, records.Lines.Single(line => line.Id == 49) with { Id = reference, SketchId = sketch }],
            SketchPlanes = new Dictionary<int, FamilySketchPlane>(records.SketchPlanes) { [sketch] = new([0, 0, 1], null) },
            ArcAlignments = alignments,
        });

        Assert.Equal([Form], Built(Aligned()).Stored.Keys);
        AssertRefused(Aligned(new FamilyArcAlignment(97, new(49, 0, -1), new(reference, 0, -1), 12)));
    }

    // The side of the profile is named by no dimension: what reaches the inside of a curve that is not built is not followed.
    private static FamilyRecords Bend(FamilyRecords records) => records.Without(85).WithLine(BentSide, line => line with { IsStraight = false });

    private static FamilyRecords BentSweep() => Bend(SyntheticSweep.Pi());

    [Fact]
    public void ACurveNotBuiltThatADimensionNamesWholeStaysRefused() =>
        AssertRefused(SyntheticSweep.Pi().WithLine(BentSide, line => line with { IsStraight = false }));

    [Fact]
    public void ASweepWhoseProfileIsNotBuiltIsKept() => Assert.Equal([Sweep], Built(BentSweep()).Stored.Keys);

    [Theory]
    [InlineData("moving plane")]
    [InlineData("sweep edge")]
    public void ASweepWhosePathNothingPlacesStaysRefused(string what)
    {
        var records = BentSweep();
        AssertRefused(what == "moving plane"
            // The plane of the path is one a label may move.
            ? records with { Planes = [.. records.Planes.Select(plane => plane.ElementId == 4 ? plane with { ReferenceName = 12 } : plane)] }
            : records with { SweepEdges = new Dictionary<int, FamilySweepEdge> { [61] = new(99, 0, 0, 1, false, false) } });
    }

    [Fact]
    public void ASweepAlongTheEdgesOfACapIsKeptWithThatCap()
    {
        var records = Bend(SyntheticCapPath.Records(true, false, 0.5));

        var model = Built(records);

        var kept = model.Stored[Sweep];
        // The offset of the cap is one of the places: a type that moves it is not drawn from the stored faces.
        Dictionary<long, double> Values(double distance) => new()
        {
            [Width] = 2, [SyntheticSweep.Height] = 2, [SyntheticSweep.Depth] = 0.2, [SyntheticCapPath.Distance] = distance,
        };
        var saved = FamilySolver.Solve(model, Values(0.5), keepStored: true);
        Assert.Null(saved.Refusal);
        Assert.All(kept.Variables, variable => Assert.Equal(model.Variables[variable].Stored, saved.Positions![variable], 1e-9));
        var moved = FamilySolver.Solve(model, Values(0.9), keepStored: true);
        Assert.True(moved.Refusal != null
            || kept.Variables.Any(variable => Math.Abs(moved.Positions![variable] - model.Variables[variable].Stored) > 0.1));
    }

    // With a form kept as stored, a row shaped as saved is left to the whole stored shape. A row that gives a painted family
    // another finish, which that shape cannot follow, stays with the model, and the rows beside it keep the stored shape.
    [Fact]
    public void ARowWithAnotherFinishStaysWithTheModelBesideAKeptForm()
    {
        const int steel = 401, brass = 402;
        var records = TwoForms(forms => forms with
        {
            HasPaint = true,
            Associations = [new(SyntheticFamily.Extrusion, -1002107, Finish)], // the material of an element
            UsedParameters = new HashSet<long> { Width, SyntheticFamily.Height },
        });
        var model = Built(records);
        var positions = model.Variables.Select(variable => variable.Stored).ToArray();
        static Element Of(int id, IEnumerable<GeoFace> faces)
        {
            var geometry = new GeometryData();
            geometry.Faces.AddRange(faces);
            return new() { Id = id, UniqueId = "form" + id, Geometry = geometry };
        }
        static RvtFamilyType Type(string name, int finish)
        {
            static Parameter Value(long id, StorageType storage, object value) =>
                new() { Id = (int)id, StorageType = storage, Value = value };
            return new(name,
            [
                Value(Width, StorageType.Double, 3.0), Value(SyntheticFamily.Height, StorageType.Double, 2.0),
                Value(Finish, StorageType.ElementId, finish),
            ]);
        }
        var types = FamilyTypeCatalogTests.Types(Type("saved", steel));
        var info = new RevitFileInfo { FamilyOwnerId = 5, IsStandaloneFamily = true };
        info.Elements.AddRange(
        [
            Of(SyntheticFamily.Extrusion, FamilyExtrusionBuilder.Faces(Assert.Single(model.Extrusions), positions, _ => steel)),
            Of(Form, CutterWorld.Box(5, 0, 0, 6, 1, 1)),
            new() { Id = steel, UniqueId = "steel", CategoryId = (int)BuiltIns.BuiltInCategory.OST_Materials },
            new() { Id = brass, UniqueId = "brass", CategoryId = (int)BuiltIns.BuiltInCategory.OST_Materials },
        ]);
        FamilyElementFacts[] facts =
        [
            new(SyntheticFamily.Extrusion, "ExtrusionElem", true, true, false, true, false),
            new(Form, "ExtrusionElem", true, true, false, true, false),
        ];
        info.Family = new FamilyData { Elements = facts, ElementRecordsRead = true, Types = types, Records = records };
        var document = RvtDocument.FromInfo(info);
        RvtFamilyType[] rows = [Type("same", steel), Type("painted", brass)];
        document.RawData.FamilyCatalog = new([.. rows.Select(row => new RvtCatalogType(row.Name, row, null))], null,
            new FamilyData
            {
                Elements = facts, ElementRecordsRead = true, Types = FamilyTypeCatalog.Extended(types, rows), Records = records,
            },
            [1, 2]);

        var shapes = Enumerable.Range(0, 2).Select(row => ElementMeshes.ComputeCatalogType(document, row)).ToList();

        Assert.All(shapes, shape => Assert.Null(shape.Refusal));
        Assert.Contains(shapes[1].Elements!.SelectMany(element => element.Meshes), mesh => mesh.MaterialId == brass);
        var moved = document.RawData.FamilyCatalog.Data!.Prepared!.MovedTexts;
        Assert.NotNull(moved[1]);
        Assert.Null(moved[2]);
    }

    // A box whose right side the width places, and a cube the file stores, two feet high and apart from it, joined with it.
    private static FamilyPreparation Kept(bool follows, long? material)
    {
        FamilyVariable[] variables =
            [new(0, true), new(3, false), new(0, true), new(1, true), new(0, true), new(2, true), new(3, false), new(9, false)];
        var box = new FamilyExtrusion(50, [[new(0, 2, -1), new(1, 2, -1), new(1, 3, -1), new(0, 3, -1)]], 2, 4, 5,
            new Dictionary<FamilyFaceKey, int>(), null, null);
        GeoFace Face(double[] normal, params double[][] corners) =>
            new(corners[0], normal) { OuterVertices = [.. corners], NestedRenderStyleId = 7 };
        var held = new GeoFace[]
        {
            Face([0, 0, -1], [8, 0, 0], [8, 1, 0], [9, 1, 0], [9, 0, 0]), Face([0, 0, 1], [8, 0, 2], [9, 0, 2], [9, 1, 2], [8, 1, 2]),
            Face([0, -1, 0], [8, 0, 0], [9, 0, 0], [9, 0, 2], [8, 0, 2]), Face([0, 1, 0], [8, 1, 0], [8, 1, 2], [9, 1, 2], [9, 1, 0]),
            Face([-1, 0, 0], [8, 0, 0], [8, 0, 2], [8, 1, 2], [8, 1, 0]), Face([1, 0, 0], [9, 0, 0], [9, 1, 0], [9, 1, 2], [9, 0, 2]),
        };
        // Variable 6 is a place of the cube tied to the right side of the box, variable 7 one nothing holds.
        var model = new FamilyModel(variables, [new([new(1, 1)], Width, 1, 0, 70),
            .. follows ? new FamilyEquation[] { new([new(6, 1), new(1, -1)], null, 1, 0, 71) } : []], [box])
        {
            Combinations = [new(60, [50, 51])],
            Frozen = new Dictionary<int, IReadOnlyList<GeoFace>> { [51] = held },
            Stored = new Dictionary<int, FamilyStoredPlaces>
            {
                [51] = new([follows ? 6 : 7], new("unsupported-construct", "curve 48"), null, material),
            },
        };
        var prepared = FamilyTypeProgramTests.Prepared(model);
        return prepared with
        {
            Faces = prepared.Faces!.ToDictionary(pair => pair.Key, _ => new GeoFace([0, 0, 0], [0, 0, 1]) { NestedRenderStyleId = 7 }),
            Elements = [60],
            SavedValues = new Dictionary<long, double> { [Width] = 3, [Finish] = 7 },
        };
    }

    [SkippableFact]
    public void AKeptFormIsDrawnOnlyWhereItsPlacesStayAsInCSharp()
    {
        Assert.Equal(["", "unsupported-construct"],
            FamilyTypeProgramTests.AssertSame(Kept(follows: true, null), [(Width, 3)], [(Width, 4)]));
        // A place nothing holds stays where it is stored.
        Assert.Equal(["", ""], FamilyTypeProgramTests.AssertSame(Kept(follows: false, null), [(Width, 3)], [(Width, 4)]));
    }

    // A measured value given as saved is that of the type only while what it measures stays where it is stored.
    [SkippableFact]
    public void ATypeThatMovesWhatAMeasuredParameterMeasuresIsRefusedAsInCSharp()
    {
        foreach (var (place, refusal) in new[] { (6, "underdetermined"), (7, "") })
        {
            var prepared = Kept(follows: true, null);
            prepared = prepared with
            {
                Model = prepared.Model! with
                {
                    Stored = new Dictionary<int, FamilyStoredPlaces>(), Frozen = new Dictionary<int, IReadOnlyList<GeoFace>>(),
                    Combinations = [], Measured = [new([place], new("underdetermined", "measured"))],
                },
                Elements = [50],
            };

            Assert.Equal(["", refusal], FamilyTypeProgramTests.AssertSame(prepared, [(Width, 3)], [(Width, 4)]));
        }
    }

    [SkippableFact]
    public void ThePageCanResizeAnAdjacentBoxWithAVerifiedHold()
    {
        var prepared = Kept(follows: false, null);
        var box = prepared.Model!;
        var model = box with
        {
            Variables = [box.Variables[0] with { Anchored = false }, .. box.Variables.Skip(1)],
            Equations = [new([new(1, 1), new(0, -1)], Width, 1, 0, 70)],
            HoldOrder = [new(0, true)],
        };

        Assert.Equal(["", ""], FamilyTypeProgramTests.AssertSame(prepared with { Model = model }, [(Width, 3)], [(Width, 4)]));
    }

    [SkippableFact]
    public void AKeptFormGivenAnotherMaterialIsRefusedAsInCSharp() =>
        Assert.Equal(["", "unsupported-construct", "underdetermined"], FamilyTypeProgramTests.AssertSame(Kept(follows: false, Finish),
            [(Width, 3), (Finish, 7)], [(Width, 3), (Finish, 9)], [(Width, 3)]));

    // The two answers are compared whole, so the page has to name the same form.
    [SkippableFact]
    public void ThePageNamesTheKeptFormThatATypeLeavesFreeAsCSharpDoes()
    {
        const long total = 555;
        var prepared = Kept(follows: false, null);
        var kept = prepared.Model!;
        // Two places nothing holds but their sum, stored as 3 and 9.
        var model = kept with
        {
            Equations = [.. kept.Equations, new([new(6, 1), new(7, 1)], total, 1, 0, 72)],
            Stored = new Dictionary<int, FamilyStoredPlaces> { [51] = kept.Stored[51] with { Variables = [6, 7] } },
        };

        Assert.Equal(["", "underdetermined"], FamilyTypeProgramTests.AssertSame(prepared with { Model = model },
            [(Width, 3), (total, 12)], [(Width, 3), (total, 13)]));
    }

    [SkippableFact]
    public void ThePageNamesTheMissingMaterialOfAKeptFormBeforeAMissingCutAsCSharpDoes()
    {
        const long cuts = 556;
        var prepared = Kept(follows: false, Finish);
        var model = prepared.Model! with { VoidCutParameters = new Dictionary<int, long> { [50] = cuts } };

        Assert.Equal(["underdetermined"], FamilyTypeProgramTests.AssertSame(prepared with { Model = model }, [(Width, 3)]));
    }

    // What Revit does with a semi-axis the relations leave free was not shown: only beside a kept form does an ellipse none of
    // whose places moved stay.
    [Fact]
    public void AFreeEllipseStaysOnlyInAFamilyWithAKeptForm()
    {
        FamilyVariable[] variables =
            [new(2, false), new(-2, false), new(0, false), new(0, false), new(1, false), new(0, false), new(0, false), new(2, false), new(1, false), new(9, false)];
        var half = new FamilyArcSegment(5, 6, 7, 1, 0, 2, 9) { RadiusV = 8 };
        var oval = new FamilyExtrusion(50, [[new(0, 2, -1), new(1, 2, -1)]], 2, 3, 4, new Dictionary<FamilyFaceKey, int>(), null, null,
            [[half, half with { StartQuarter = 2 }]]);
        var model = new FamilyModel(variables, [], [oval]);
        var values = new Dictionary<long, double>();

        Assert.Equal("underdetermined", FamilySolver.Solve(model, values, keepStored: true).Refusal?.Code);
        var kept = model with { Stored = new Dictionary<int, FamilyStoredPlaces> { [51] = new([9], new("unsupported-construct", "curve 48")) } };
        Assert.Null(FamilySolver.Solve(kept, values, keepStored: true).Refusal);
    }
}
