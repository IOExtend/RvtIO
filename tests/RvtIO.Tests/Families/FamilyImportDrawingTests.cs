using System.Text.Json;
using RvtIO.Families;
using RvtIO.Internal;
using RvtIO.Meshes;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

// A loaded family that holds an imported drawing and nothing else (NestedShape.Imports), used as the instance inside another loaded
// family whose type parameter chooses which drawing the instance is: the faces the document of the chosen family stores.
public partial class FamilyTypeProgramTests
{
    private const int DrawingElement = 91, DrawingSymbolA = 72, DrawingSymbolB = 73, ImportElement = 7;
    private const long DrawingChooser = 720, HostChooser = 721, OfTheInstanceChooser = 557;

    [SkippableTheory]
    [InlineData(4e-10, 8192, 4194304, 5_181_200_999L, int.MaxValue)]
    [InlineData(3.0 / (1 << 30), 4, 4194304, 5_181_200_999L, int.MaxValue)]
    [InlineData(3.0 / (1 << 30), 4, 0, 9000L, 9000)]
    [InlineData(2e-10, 1, 0, 9000L, 9000)]
    public void Saved_drawing_fills_preserve_area_and_material_in_the_page(double width, double height, double offset, long style, int material)
    {
        var document = FamilyImportTests.SavedDrawing(width, height, offset, style);
        var expected = ElementMeshes.ComputeFamilyType(document, 0, smooth: true);
        Assert.Null(expected.Refusal);
        var mesh = Assert.Single(Assert.Single(expected.Elements!, e => e.ElementId == FamilyImportTests.SavedDrawingId).Meshes);
        Assert.Equal(material, mesh.MaterialId);
        CheckTriangle(mesh.Positions, mesh.Indices);

        var program = ElementMeshes.BuildFamilyTypeProgram(document, [0], 1);
        Assert.Null(program.Refusal);
        Assert.Contains(material, program.MaterialIds);
        var actual = Assert.Single(Run(program.Data!));
        Assert.Null(actual.Refusal);
        var pageMesh = Assert.Single(Assert.Single(actual.Elements!, e => e.Id == FamilyImportTests.SavedDrawingId).Meshes);
        Assert.Equal(material, pageMesh.Material);
        CheckTriangle(pageMesh.Positions, pageMesh.Indices);

        void CheckTriangle(double[] positions, int[] indices)
        {
            Assert.Equal(3, indices.Length);
            int a = 3 * indices[0], b = 3 * indices[1], c = 3 * indices[2];
            double area = Math.Abs((positions[b] - positions[a]) * (positions[c + 1] - positions[a + 1])
                - (positions[b + 1] - positions[a + 1]) * (positions[c] - positions[a])) / 2;
            Assert.InRange(area / (width * height / 2), 1 - 1e-12, 1 + 1e-12);
        }
    }

    [Fact]
    public void APositiveAreaFillThatCannotBeTriangulatedRefusesTheSavedTypeAndThePage()
    {
        var document = FamilyImportTests.SavedDrawing(5e-13);
        var shape = ElementMeshes.ComputeFamilyType(document, 0);
        Assert.Equal("unsupported-construct", shape.Refusal?.Code);
        Assert.Null(shape.Elements);

        var program = ElementMeshes.BuildFamilyTypeProgram(document, [0], 1);
        Assert.Equal(shape.Refusal, program.Refusal);
        Assert.Null(program.Data);
    }

    private static GeoFace Square(double side, int style) => new([0, 0, 0], [0, 0, 1])
    {
        OuterVertices = [[0, 0, 0], [side, 0, 0], [side, side, 0], [0, side, 0]], RenderStyleId = style,
    };

    [SkippableTheory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void AnImportsOnlyFamilyRefinesFreeFormsButNotDrawings(bool freeForm, bool fineEdges)
    {
        var surface = ExactSurface.Cylinder([0, 0, 0], [1, 0, 0], [0, 1, 0], [0, 0, 1], 1);
        double[] At(int i, double z) => [Math.Cos(i * Math.PI / 4), Math.Sin(i * Math.PI / 4), z];
        var body = new GeometryData();
        for (int i = 0; i < 8; i++)
        {
            double angle = (i + 0.5) * Math.PI / 4;
            body.Faces.Add(new GeoFace(At(i, 0), [Math.Cos(angle), Math.Sin(angle), 0])
            {
                OuterVertices = [At(i, 0), At(i + 1, 0), At(i + 1, 2), At(i, 2)], Surface = surface, GeometryNode = 1, RenderStyleId = 7,
            });
        }
        body.Faces.Add(new GeoFace(At(0, 2), [0, 0, 1]) { OuterVertices = Enumerable.Range(0, 8).Select(i => At(i, 2)).ToList(), GeometryNode = 1, RenderStyleId = 8 });
        body.Faces.Add(new GeoFace(At(7, 0), [0, 0, -1]) { OuterVertices = Enumerable.Range(0, 8).Reverse().Select(i => At(i, 0)).ToList(), GeometryNode = 1, RenderStyleId = 8 });
        string className = freeForm ? FamilyRules.FreeFormClass : FamilyRules.ImportClass;
        var records = new FamilyRecords([], [], [], [], [], [], [], [], new HashSet<long>(), [],
            Imports: new HashSet<int> { ImportElement }) { FreeForms = freeForm ? new HashSet<int> { ImportElement } : new HashSet<int>() };
        var data = new FamilyData
        {
            Records = records, Types = new(0, [new RvtFamilyType("Saved", [])]),
            Elements = [new(ImportElement, className, true, true, false, true, false)],
        };
        var info = new RevitFileInfo
        {
            FineCircularEdges = fineEdges, Elements = [new Element { Id = ImportElement, NativeRootClassName = className, Geometry = body }],
        };
        var nested = new NestedFamilyData(new(999, 1, 5, new Dictionary<long, long>()), data, new(null!, null!, [], []));
        var (shape, refusal) = FamilyNested.Prepare(nested, info);
        Assert.Null(refusal);
        var placement = new FamilyPlacement(Standing, NestedSymbol, NestedSymbol, [0, 1, 2], Identity, null);
        var host = records with { Symbols = [new(NestedSymbol, 999, [], new Dictionary<int, FamilyLocalPlane>())] };
        var model = new FamilyModel([new(0, true), new(0, true), new(0, true)], [], []) { Placements = [placement] };
        var state = new NestedPlacementState(shape!, body.Faces.Select((face, i) => (face, i))
            .ToDictionary(item => (ImportElement, FamilyNested.ImportKey(item.i)), item => item.face));
        var prepared = new FamilyPreparation(model, new Dictionary<(int, FamilyFaceKey), GeoFace>(), [Standing], null)
        {
            Nested = new Dictionary<int, NestedPlacementState> { [Standing] = state },
        };
        var values = new Dictionary<long, double>();
        // The ordinary stored-instance path (also used beside other forms) is the refinement control.
        var carried = new CarriedInstance(body.Faces, new Dictionary<long, double?>(),
            new("unsupported-construct", "stored fixture"), Cut: freeForm && fineEdges);
        Check(0);
        Check(ElementMeshes.SmoothFacets);

        void Check(int facets)
        {
            var control = ElementMeshes.CarriedMeshes(carried, MaterialOf, facets > 0).Meshes
                .Select(m => (m.MaterialId, Triangles: m.Indices.Length / 3)).OrderBy(m => m.MaterialId).ToArray();
            if (facets > 0 && carried.Cut) Assert.True(control.Sum(m => m.Triangles) > 28);
            else Assert.Equal([(7, 16), (8, 12)], control);
            var computed = ElementMeshes.ComputeShape(prepared, host, values, MaterialOf, facets);
            Assert.Null(computed.Refusal);
            Assert.Equal(control, computed.Elements!.SelectMany(e => e.Meshes).OrderBy(m => m.MaterialId).Select(m => (m.MaterialId, m.Indices.Length / 3)));
            var (page, _) = FamilyTypeProgram.Describe(prepared, host, [values], MaterialOf, IsMaterial, Scale, facets);
            var result = Assert.Single(Run(page));
            Assert.Null(result.Refusal);
            Assert.Equal(control, result.Elements!.SelectMany(e => e.Meshes).OrderBy(m => m.Material).Select(m => (m.Material, m.Indices.Length / 3)));
        }
    }

    // The drawing of a family of the given id: one square face of the given side.
    private static NestedPlacementState Drawing(long family, double side, int style)
    {
        var shape = new NestedShape
        {
            Link = new(family, 1, family + 1000, new Dictionary<long, long>()), Model = new FamilyModel([], [], []),
            Formulas = new FamilyFormulas(null!, null!, new Dictionary<long, FamilyFormulas.Row>(), []),
            TypeValues = new Dictionary<long, double>(), Imports = [ImportElement],
            Stored = new Dictionary<int, IReadOnlyList<GeoFace>> { [ImportElement] = [Square(side, style)] },
        };
        return new(shape, new Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace>
        {
            [(ImportElement, FamilyNested.ImportKey(0))] = Square(side, style),
        });
    }

    // The host stands a frame; the frame stands one or two instances of drawing A. A parameter of the frame that the host
    // gives chooses the symbol of drawing B for them in the types that name it.
    private static (FamilyPreparation Prepared, FamilyRecords Host) Chosen(bool withVariant = true, double[][]? hostBasis = null,
        int? secondMaterial = null, int? sharedVariantMaterial = null, bool savedSolid = false)
    {
        var (first, second) = (Drawing(998, 1, 7), Drawing(997, 2, 8));
        var inner = new FamilyPlacement(DrawingElement, DrawingSymbolA, DrawingSymbolA, [0, 1, 2], Identity, null);
        var frame = new FamilyModel([new(0.5, true), new(0, true), new(1, true)], [], []) { Placements = [inner] };
        var frameRecords = SyntheticFamily.Leaf() with
        {
            Associations = [new(DrawingElement, -1, DrawingChooser)],
            Symbols =
            [
                new FamilySymbolRecord(DrawingSymbolA, 998, [], new Dictionary<int, FamilyLocalPlane>())
                {
                    Associations = savedSolid ? [new(DrawingSymbolA, OfInnerFinish, LoadedFinish)] : [],
                },
                new FamilySymbolRecord(DrawingSymbolB, 997, [], new Dictionary<int, FamilyLocalPlane>()),
            ],
        };
        var saved = new Dictionary<long, double> { [DrawingChooser] = DrawingSymbolA };
        var frameRows = new Dictionary<long, FamilyFormulas.Row>
        {
            [DrawingChooser] = new(DrawingChooser, StorageType.Integer, null, false, new(DrawingSymbolA)),
        };
        if (savedSolid)
        {
            saved[LoadedFinish] = 9;
            frameRows[LoadedFinish] = new(LoadedFinish, StorageType.ElementId, null, false, new(9));
            first = FinishedCylinder(inner, frameRecords, saved);
        }
        NestedPlacementState WithVariant(NestedPlacementState state, NestedPlacementState variant) => withVariant
            ? state with { Variants = new Dictionary<int, NestedPlacementState> { [DrawingSymbolB] = variant } } : state;
        var drawings = new Dictionary<int, NestedPlacementState> { [DrawingElement] = WithVariant(first, second) };
        if (secondMaterial is int material)
        {
            // The saved drawing geometry is shared; the alternate can be prepared separately or share its geometry too.
            int other = DrawingElement + 1;
            frame = new FamilyModel([.. frame.Variables, new(4.5, true)], [], [])
            {
                Placements = [inner, inner with { ElementId = other, Origin = [3, 1, 2] }],
            };
            frameRecords = frameRecords with { Associations = [.. frameRecords.Associations, new(other, -1, DrawingChooser)] };
            var otherVariant = Drawing(997, 2, sharedVariantMaterial ?? 8);
            if (sharedVariantMaterial != null) otherVariant = otherVariant with { Shape = second.Shape };
            drawings[other] = WithVariant(Drawing(998, 1, material) with { Shape = first.Shape }, otherVariant);
        }
        var preparedFrame = new FamilyPreparation(frame, new Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace>(), [], null)
        {
            Nested = drawings,
        };
        var frameShape = new NestedShape
        {
            Link = new(999, 1, 5, new Dictionary<long, long> { [OfTheInstanceChooser] = DrawingChooser }),
            Model = frame, TypeValues = saved, Inner = new NestedInner(preparedFrame, frameRecords),
            Formulas = new FamilyFormulas(null!, null!, frameRows, []),
        };
        var host = SyntheticFamily.Leaf() with
        {
            Associations = [new(Standing, OfTheInstanceChooser, HostChooser)],
            Symbols = [new FamilySymbolRecord(NestedSymbol, 999, [], new Dictionary<int, FamilyLocalPlane>())],
        };
        var placement = new FamilyPlacement(Standing, NestedSymbol, NestedSymbol, [0, 1, 2], hostBasis ?? Identity, null);
        var model = new FamilyModel([new(1.5, true), new(0.25, true), new(2, true)], [], []) { Placements = [placement] };
        var state = new NestedPlacementState(frameShape, new Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace>())
        {
            Given = FamilyNested.GivenByHost(frameShape, placement, host),
        };
        return (new FamilyPreparation(model, new Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace>(), [Standing], null)
        {
            Nested = new Dictionary<int, NestedPlacementState> { [Standing] = state },
        }, host);
    }

    private static NestedPlacementState FinishedCylinder(FamilyPlacement placement, FamilyRecords frame, Dictionary<long, double> saved)
    {
        var model = Model(SyntheticRevolution.Cylinder());
        var shape = new NestedShape
        {
            Link = new(998, 1, 6, new Dictionary<long, long> { [OfInnerFinish] = InnerFinish }),
            Model = model with { Revolutions = [model.Revolutions.Single() with { MaterialParameterId = InnerFinish }] },
            Formulas = new FamilyFormulas(null!, null!, new Dictionary<long, FamilyFormulas.Row>
            {
                [SyntheticSweep.Width] = new(SyntheticSweep.Width, StorageType.Double, null, false, new(1)),
                [SyntheticSweep.Height] = new(SyntheticSweep.Height, StorageType.Double, null, false, new(2)),
                [InnerFinish] = new(InnerFinish, StorageType.ElementId, null, false, new(7)),
            }, []),
            TypeValues = new Dictionary<long, double> { [SyntheticSweep.Width] = 1, [SyntheticSweep.Height] = 2, [InnerFinish] = 7 },
        };
        var (solution, refusal) = FamilyNested.Solve(shape, placement, frame, saved, [0.5, 0, 1]);
        Assert.True(solution != null, refusal?.ToString());
        var stored = FamilyNested.Faces(solution, placement).DistinctBy(face => (face.ElementId, face.Key))
            .ToDictionary(face => (face.ElementId, face.Key), face => new GeoFace([0, 0, 0], [0, 0, 1]) { RenderStyleId = 7 });
        return new(shape, stored) { Given = FamilyNested.GivenByHost(shape, placement, frame) };
    }

    // The frame is computed with the drawing its parameter chooses, and the page draws the same faces as C#: the square of the
    // chosen drawing, moved to where the frame and the instance stand.
    [SkippableFact]
    public void ADrawingChosenByAParameterIsDrawnInCSharpAndInThePage()
    {
        var (prepared, host) = Chosen();

        var codes = AssertSameNested(prepared, host, [(HostChooser, DrawingSymbolA)], [(HostChooser, DrawingSymbolB)]);

        Assert.Equal(["", ""], codes);
        double[] BoundsOf(int symbol) => Bounds(ElementMeshes.ComputeShape(prepared, host,
            new Dictionary<long, double> { [HostChooser] = symbol }, MaterialOf, ElementMeshes.SmoothFacets));
        // The drawing stands at (1.5 + 0.5, 0.25, 2 + 1): the saved one is 1 across, the chosen one 2.
        Assert.Equal([2.0, 3.0, 0.25, 1.25, 3.0, 3.0], BoundsOf(DrawingSymbolA).Select(value => Math.Round(value, 9)));
        Assert.Equal([2.0, 4.0, 0.25, 2.25, 3.0, 3.0], BoundsOf(DrawingSymbolB).Select(value => Math.Round(value, 9)));
    }

    [SkippableFact]
    public void TwoPlacementsCanChooseSeparatelyPreparedDrawingsInThePage()
    {
        var (prepared, host) = Chosen(secondMaterial: 7);
        var values = new Dictionary<long, double> { [HostChooser] = DrawingSymbolB };
        var expected = ElementMeshes.ComputeShape(prepared, host, values, MaterialOf, ElementMeshes.SmoothFacets);
        Assert.Null(expected.Refusal);
        Assert.Equal(4, expected.Elements!.SelectMany(element => element.Meshes).Sum(mesh => mesh.Indices.Length / 3));

        Assert.Equal(["", ""], AssertSameNested(prepared, host, [(HostChooser, DrawingSymbolA)], [(HostChooser, DrawingSymbolB)]));
    }

    [SkippableFact]
    public void ATypeCanReplaceAMaterialBoundSolidWithADrawingInThePage()
    {
        var (prepared, host) = Chosen(savedSolid: true);
        IReadOnlyDictionary<long, double>[] values =
        [
            new Dictionary<long, double> { [HostChooser] = DrawingSymbolA },
            new Dictionary<long, double> { [HostChooser] = DrawingSymbolB },
        ];
        var expected = values.Select(type => ElementMeshes.ComputeShape(prepared, host, type, MaterialOf, ElementMeshes.SmoothFacets)).ToArray();
        Assert.All(expected, shape => Assert.Null(shape.Refusal));
        Assert.Equal([9], MaterialsOf(expected[0]));
        Assert.Equal([8], MaterialsOf(expected[1]));
        Assert.Equal(2, Assert.Single(Assert.Single(expected[1].Elements!).Meshes).Indices.Length / 3);

        var (data, materials) = FamilyTypeProgram.Describe(prepared, host, values, MaterialOf, IsMaterial, Scale, ElementMeshes.SmoothFacets);
        Assert.Contains(9, materials);
        Assert.Contains(8, materials);
        Compare(expected, Run(data), "solid and drawing", prepared);
    }

    [SkippableTheory]
    [InlineData(DrawingSymbolA, 7, 8)]
    [InlineData(DrawingSymbolB, 8, 9)]
    public void DrawingsUseTheMaterialsOfTheSelectedPlacementInThePage(int symbol, int first, int second)
    {
        var (prepared, host) = Chosen(secondMaterial: 8, sharedVariantMaterial: 9);
        var values = new Dictionary<long, double> { [HostChooser] = symbol };
        var expected = ElementMeshes.ComputeShape(prepared, host, values, MaterialOf, ElementMeshes.SmoothFacets);
        Assert.Null(expected.Refusal);
        (int, int)[] counts = [(first, 2), (second, 2)];
        Assert.Equal(counts, Assert.Single(expected.Elements!).Meshes.Select(mesh => (mesh.MaterialId, mesh.Indices.Length / 3)));

        var (data, materials) = FamilyTypeProgram.Describe(prepared, host, [values], MaterialOf, IsMaterial, Scale, ElementMeshes.SmoothFacets);
        using var description = JsonDocument.Parse(data);
        Assert.Equal(2, description.RootElement.GetProperty("shapes").EnumerateArray().Count(shape => shape.TryGetProperty("imports", out _)));
        var actual = Assert.Single(Run(data));
        Assert.Null(actual.Refusal);
        Assert.Equal(counts, Assert.Single(actual.Elements!).Meshes.Select(mesh => (mesh.Material, mesh.Indices.Length / 3)));
        Assert.Contains(first, materials);
        Assert.Contains(second, materials);
        Compare([expected], [actual], "repeated drawings", prepared);
    }

    // The host is mirrored across x, or turned a quarter about z: the drawing goes with the frame, in C# and in the page. The frame
    // stands at (1.5, 0.25, 2) and holds the drawing at (0.5, 0, 1) of its own, 1 across (A) or 2 (B).
    [SkippableTheory]
    [InlineData(true, new[] { 0.0, 1.0, 0.25, 1.25, 3, 3 }, new[] { -1.0, 1.0, 0.25, 2.25, 3, 3 })]
    [InlineData(false, new[] { 0.5, 1.5, 0.75, 1.75, 3, 3 }, new[] { -0.5, 1.5, 0.75, 2.75, 3, 3 })]
    public void ADrawingChosenByAParameterIsPlacedWithAMirroredOrTurnedHost(bool mirrored, double[] first, double[] second)
    {
        double[][] basis = mirrored ? [[-1, 0, 0], [0, 1, 0], [0, 0, 1]] : [[0, 1, 0], [-1, 0, 0], [0, 0, 1]];
        var (prepared, host) = Chosen(hostBasis: basis);

        var codes = AssertSameNested(prepared, host, [(HostChooser, DrawingSymbolA)], [(HostChooser, DrawingSymbolB)]);

        Assert.Equal(["", ""], codes);
        double[] BoundsOf(int symbol) => Bounds(ElementMeshes.ComputeShape(prepared, host,
            new Dictionary<long, double> { [HostChooser] = symbol }, MaterialOf, ElementMeshes.SmoothFacets));
        Assert.Equal(first, BoundsOf(DrawingSymbolA).Select(value => Math.Round(value, 9)));
        Assert.Equal(second, BoundsOf(DrawingSymbolB).Select(value => Math.Round(value, 9)));
    }

    private const int ThirdDrawingSymbol = 74;
    private const long OtherHostChooser = 722;

    // The instance of the host is of the drawing that two of its parameters choose: the one drawing, however the rows are ordered.
    private static (FamilyPreparation Prepared, FamilyRecords Host) TwoSelectors(bool reversed)
    {
        var placement = new FamilyPlacement(Standing, DrawingSymbolA, DrawingSymbolA, [0, 1, 2], Identity, null);
        FamilyAssociation[] rows = [new(Standing, -1, HostChooser), new(Standing, -1, OtherHostChooser)];
        var host = SyntheticFamily.Leaf() with
        {
            Associations = reversed ? [rows[1], rows[0]] : rows,
            Symbols =
            [
                new FamilySymbolRecord(DrawingSymbolA, 998, [], new Dictionary<int, FamilyLocalPlane>()),
                new FamilySymbolRecord(DrawingSymbolB, 997, [], new Dictionary<int, FamilyLocalPlane>()),
                new FamilySymbolRecord(ThirdDrawingSymbol, 996, [], new Dictionary<int, FamilyLocalPlane>()),
            ],
        };
        var state = Drawing(998, 1, 7) with
        {
            Variants = new Dictionary<int, NestedPlacementState>
            {
                [DrawingSymbolB] = Drawing(997, 2, 8), [ThirdDrawingSymbol] = Drawing(996, 3, 9),
            },
        };
        var prepared = new FamilyPreparation(new([new(1, true), new(0, true), new(0, true)], [], []) { Placements = [placement] },
            new Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace>(), [Standing], null)
        {
            Nested = new Dictionary<int, NestedPlacementState> { [Standing] = state },
        };
        return (prepared, host);
    }

    // Two selectors that choose different drawings give the instance no one type; in either order they are refused, as the base does.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SelectorsThatChooseDifferentDrawingsAreRefusedInEitherOrder(bool reversed)
    {
        var (prepared, host) = TwoSelectors(reversed);

        var shape = ElementMeshes.ComputeShape(prepared, host, new Dictionary<long, double>
        {
            [HostChooser] = DrawingSymbolB, [OtherHostChooser] = ThirdDrawingSymbol,
        }, MaterialOf, ElementMeshes.SmoothFacets);

        Assert.NotNull(shape.Refusal);
    }

    // Selectors that agree choose the same drawing in either order, the control of the refusal above: 2 feet for B, 3 for C.
    [Theory]
    [InlineData(false, DrawingSymbolB, 2.0)]
    [InlineData(true, DrawingSymbolB, 2.0)]
    [InlineData(false, ThirdDrawingSymbol, 3.0)]
    [InlineData(true, ThirdDrawingSymbol, 3.0)]
    public void SelectorsThatAgreeChooseTheSameDrawingInEitherOrder(bool reversed, int symbol, double width)
    {
        var (prepared, host) = TwoSelectors(reversed);

        var shape = ElementMeshes.ComputeShape(prepared, host, new Dictionary<long, double>
        {
            [HostChooser] = symbol, [OtherHostChooser] = symbol,
        }, MaterialOf, ElementMeshes.SmoothFacets);

        Assert.Null(shape.Refusal);
        var bounds = Bounds(shape);
        Assert.Equal(width, bounds[1] - bounds[0], 9);
    }

    // A symbol of another loaded family that no drawing is known for cannot be told from the saved one: the type is refused, in the
    // page as in C#.
    [SkippableFact]
    public void ASymbolWithoutADrawingIsRefusedInCSharpAndInThePage()
    {
        var (prepared, host) = Chosen(withVariant: false);

        var codes = AssertSameNested(prepared, host, [(HostChooser, DrawingSymbolA)], [(HostChooser, DrawingSymbolB)]);

        Assert.Equal(["", "unsupported-construct"], codes);
    }

    // The host itself stands drawing A and a parameter of it chooses drawing B: the page draws the chosen one as C# does.
    [SkippableFact]
    public void AHostCanChooseTheDrawingOfItsOwnInstanceInCSharpAndInThePage()
    {
        var (first, second) = (Drawing(998, 1, 7), Drawing(997, 2, 8));
        var placement = new FamilyPlacement(Standing, DrawingSymbolA, DrawingSymbolA, [0, 1, 2], Identity, null);
        var host = SyntheticFamily.Leaf() with
        {
            Associations = [new(Standing, -1, HostChooser)],
            Symbols =
            [
                new FamilySymbolRecord(DrawingSymbolA, 998, [], new Dictionary<int, FamilyLocalPlane>()),
                new FamilySymbolRecord(DrawingSymbolB, 997, [], new Dictionary<int, FamilyLocalPlane>()),
            ],
        };
        var state = first with { Variants = new Dictionary<int, NestedPlacementState> { [DrawingSymbolB] = second } };
        var prepared = new FamilyPreparation(new([new(1, true), new(0, true), new(0, true)], [], []) { Placements = [placement] },
            new Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace>(), [Standing], null)
        {
            Nested = new Dictionary<int, NestedPlacementState> { [Standing] = state },
        };

        Assert.Equal(["", ""], AssertSameNested(prepared, host, [(HostChooser, DrawingSymbolA)], [(HostChooser, DrawingSymbolB)]));
        var chosen = ElementMeshes.ComputeShape(prepared, host, new Dictionary<long, double> { [HostChooser] = DrawingSymbolB },
            MaterialOf, ElementMeshes.SmoothFacets);
        Assert.Equal([1.0, 3.0, 0.0, 2.0, 0.0, 0.0], Bounds(chosen).Select(value => Math.Round(value, 9)));
    }

    [SkippableFact]
    public void AReplacementNeedsAMatchingTypeForNumbersItsSymbolDoesNotHold()
    {
        const int Unmatched = DrawingSymbolB + 1;
        const long Code = 930, SymbolCode = 931;
        var placement = new FamilyPlacement(Standing, DrawingSymbolA, DrawingSymbolA, [0, 1, 2], Identity, null);
        var host = SyntheticFamily.Leaf() with
        {
            Associations = [new(Standing, -1, HostChooser)],
            Symbols =
            [
                Symbol(DrawingSymbolA, 998, 2), Symbol(DrawingSymbolB, 997, 1), Symbol(Unmatched, 997, 2),
            ],
        };
        FamilySymbolRecord Symbol(int id, int family, int code) => new(id, family, [], new Dictionary<int, FamilyLocalPlane>())
        {
            Wholes = new Dictionary<long, long> { [SymbolCode] = code },
        };
        var type = new Dictionary<long, double> { [Code] = 1, [SyntheticSweep.Width] = 1, [SyntheticSweep.Height] = 9 };
        var shape = new NestedShape
        {
            Link = new(997, 1, 6, new Dictionary<long, long> { [SymbolCode] = Code }),
            Model = Model(SyntheticRevolution.Cylinder()), TypeValues = type, Types = [type],
            Formulas = new FamilyFormulas(null!, null!, new Dictionary<long, FamilyFormulas.Row>
            {
                [Code] = new(Code, StorageType.Integer, null, false, new(1)),
                [SyntheticSweep.Width] = new(SyntheticSweep.Width, StorageType.Double, null, false, new(1)),
                [SyntheticSweep.Height] = new(SyntheticSweep.Height, StorageType.Double, null, false, new(9)),
            }, []),
        };
        var (built, refusal) = FamilyNested.SolveValues(shape, placement, type, [0, 0, 0]);
        Assert.True(built != null, refusal?.ToString());
        var faces = FamilyNested.Faces(built!, placement).DistinctBy(face => (face.ElementId, face.Key))
            .ToDictionary(face => (face.ElementId, face.Key), face => face.Face);
        var variant = new NestedPlacementState(shape, faces);
        var state = new NestedPlacementState(shape.Relinked(shape.Link with { HostFamilyId = 998 }), faces)
        {
            Variants = new Dictionary<int, NestedPlacementState> { [DrawingSymbolB] = variant, [Unmatched] = variant },
        };
        var prepared = new FamilyPreparation(new([new(0, true), new(0, true), new(0, true)], [], []) { Placements = [placement] },
            new Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace>(), [Standing], null)
        {
            Nested = new Dictionary<int, NestedPlacementState> { [Standing] = state },
        };

        Assert.Equal(["", "", "unsupported-construct"], AssertSameNested(prepared, host,
            [(HostChooser, DrawingSymbolA)], [(HostChooser, DrawingSymbolB)], [(HostChooser, Unmatched)]));
        var matched = ElementMeshes.ComputeShape(prepared, host, new Dictionary<long, double> { [HostChooser] = DrawingSymbolB },
            MaterialOf, ElementMeshes.SmoothFacets);
        var bounds = Bounds(matched);
        Assert.Equal(9, bounds[5] - bounds[4], 9);
    }

    private static NestedShape TwoTypes(double secondGap, bool typeParameter) => new()
    {
        Link = new(999, 1, 5, new Dictionary<long, long>()), Model = new FamilyModel([], [], []),
        Formulas = new FamilyFormulas(null!, null!, new Dictionary<long, FamilyFormulas.Row>
        {
            [1] = new(1, StorageType.Double, null, false, new(1)) { Instance = !typeParameter },
        }, []),
        TypeValues = new Dictionary<long, double> { [1] = 1 },
        Types = [new Dictionary<long, double> { [1] = 1 }, new Dictionary<long, double> { [1] = secondGap }],
        TypeNames = ["A", "B"],
    };

    // Two types that differ in a number the symbols do not hold are told apart by the name the symbol has, when exactly one type
    // has it and the numbers of the symbol allow it.
    [Theory]
    [InlineData("B", 1)]
    [InlineData("A", 0)]
    [InlineData("C", -1)]
    [InlineData(null, -1)]
    public void ASymbolIsTheTypeOfTheLoadedFamilyItIsNamedBy(string? name, int type)
    {
        var shape = TwoTypes(2, typeParameter: true);

        var found = FamilyNested.Untyped(shape, new Dictionary<long, double>(), new Dictionary<long, double>(), saved: false, name);

        if (type < 0) Assert.Null(found);
        else Assert.Same(shape.Types[type], found);
    }

    // A name only tells types apart that the numbers of the symbol allow: a symbol whose numbers no type has is the one of none, whatever
    // it is named.
    [Fact]
    public void ASymbolNamedAfterATypeWhoseNumbersItDoesNotHoldIsNoSuchType()
    {
        var shape = new NestedShape
        {
            Link = new(999, 1, 5, new Dictionary<long, long>()), Model = new FamilyModel([], [], []),
            Formulas = new FamilyFormulas(null!, null!, new Dictionary<long, FamilyFormulas.Row>(), []),
            TypeValues = new Dictionary<long, double> { [1] = 1, [2] = 1 },
            Types = [new Dictionary<long, double> { [1] = 1, [2] = 1 }, new Dictionary<long, double> { [1] = 2, [2] = 2 }],
            TypeNames = ["A", "B"],
        };

        Assert.Same(shape.Types[1], FamilyNested.Untyped(shape, new Dictionary<long, double> { [2] = 2 }, new Dictionary<long, double>(), true, "B"));
        Assert.Null(FamilyNested.Untyped(shape, new Dictionary<long, double> { [2] = 5 }, new Dictionary<long, double>(), true, "B"));
    }

    // A parameter of the type follows the type the host chooses; a parameter of the instance is kept when the type changes, so a
    // type that gives it another number is refused.
    [Theory]
    [InlineData(true, "")]
    [InlineData(false, "unsupported-construct")]
    public void AChosenTypeChangesTheParametersOfTheTypeAndNotOfTheInstance(bool typeParameter, string code)
    {
        var shape = TwoTypes(2, typeParameter);
        var host = SyntheticFamily.Leaf() with
        {
            Associations = [new(Standing, -1, HostChooser)],
            Symbols =
            [
                new FamilySymbolRecord(NestedSymbol, 999, [], new Dictionary<int, FamilyLocalPlane>()) { Name = "A" },
                new FamilySymbolRecord(NestedSymbol + 1, 999, [], new Dictionary<int, FamilyLocalPlane>()) { Name = "B" },
            ],
        };
        var placement = new FamilyPlacement(Standing, NestedSymbol, NestedSymbol, [], Identity, null);

        var (values, refusal) = FamilyNested.Values(shape, placement, host, new Dictionary<long, double> { [HostChooser] = NestedSymbol + 1 });

        Assert.Equal(code, refusal?.Code ?? "");
        if (code == "") Assert.Equal(2, values![1]);
    }

    // An imported drawing is drawn alone: an instance that is shown or hidden by a parameter, an array, a form or a join in the family
    // is no such family, and neither is one that is no import.
    [Theory]
    [InlineData("imports", true)]
    [InlineData("none", false)]
    [InlineData("other", false)]
    [InlineData("visibility", false)]
    [InlineData("form", false)]
    public void OnlyAFamilyOfImportsAloneIsDrawnFromItsDocument(string kind, bool expected)
    {
        var placement = new FamilyPlacement(ImportElement, DrawingSymbolA, DrawingSymbolA, [], Identity, kind == "visibility" ? 5 : null);
        var model = (kind == "form" ? Model(SyntheticRevolution.Cylinder()) : new FamilyModel([], [], []))
            with { Placements = kind == "none" ? [] : [placement] };
        var records = SyntheticFamily.Leaf() with { Imports = new HashSet<int>(kind == "other" ? [] : [ImportElement]) };

        Assert.Equal(expected, FamilyNested.ImportsOnly(model, records));
    }

    // The subcategory of an import is no relation of its geometry: it does not tie the import to anything.
    [Theory]
    [InlineData("ImportInstance.m_subcategoryId", true)]
    [InlineData("ImportInstance.m_otherId", false)]
    public void TheSubcategoryOfAnImportTiesItToNothing(string field, bool expected) =>
        Assert.Equal(expected, FamilyRules.TiesNoImport(field));
}

// Made-up families: drawings locked by an alignment to a plane, or to each other.
public class FamilyImportAlignmentTests
{
    private const int Import = 900, Symbol = 899, Other = 901;
    private const long Width = 100, Height = 101;

    private static FamilyRecords Aligned((int, int, int) first, (int, int, int) second, params int[] imports)
    {
        var leaf = SyntheticFamily.Leaf();
        return leaf with
        {
            Imports = new HashSet<int>(imports),
            Planes = [.. leaf.Planes.Select(plane => plane.ElementId == 1 ? plane with { Pinned = true } : plane)],
            Dimensions = [.. leaf.Dimensions, SyntheticFamily.Alignment(36, 0, first, second)],
            Referrers =
            [
                .. leaf.Referrers,
                .. imports.SelectMany(import => new FamilyReferrer[]
                {
                    new(import, "ImportInstance", "Element.m_id", import), new(import, "ImportInstance", "Element.m_assocLevelId", 7),
                    new(import, "ImportInstance", "Element.m_famId", 700), new(import, "ImportInstance", "InstanceInfo.InstInfoBase.m_symbolId", Symbol),
                }),
            ],
        };
    }

    // A drawing stands where the file has it, so a type that moves the plane it is locked to cannot be drawn: it is refused.
    [Fact]
    public void ATypeThatMovesThePlaneALockedImportFaceFollowsIsRefused()
    {
        var (model, refusal) = FamilyModelBuilder.Build(Aligned((3, 0, -1), (Import, 0, -1), Import));
        Assert.True(model != null, refusal?.Detail);
        var saved = FamilySolver.Solve(model!, new Dictionary<long, double> { [Width] = 3, [Height] = 2 });
        var wider = FamilySolver.Solve(model!, new Dictionary<long, double> { [Width] = 4, [Height] = 2 });
        Assert.NotNull(saved.Positions);
        Assert.Equal("unverified-anchor", wider.Refusal?.Code);
    }

    // Two drawings locked to each other name no place of the family.
    [Fact]
    public void TwoImportsLockedToEachOtherAreRefused()
    {
        var (model, refusal) = FamilyModelBuilder.Build(Aligned((Other, 0, -1), (Import, 0, -1), Import, Other));
        Assert.Null(model);
        Assert.NotNull(refusal);
    }
}
