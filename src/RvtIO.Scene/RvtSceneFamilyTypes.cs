using IOScene;
using RvtIO.Families;

namespace RvtIO.Scene;

/// <summary>One parameter of a type of a family.</summary>
/// <param name="Name">The name of the parameter; its id where the file gives no name that is read exactly.</param>
/// <param name="Text">The value as text; null where there is no text that is exactly what Revit shows.</param>
public sealed record RvtSceneFamilyValue(string Name, string? Text);

/// <summary>One type of the family of a family document.</summary>
/// <param name="Name">The name of the type.</param>
/// <param name="Parameters">All parameter values the type stores, in stored order.</param>
public sealed record RvtSceneFamilyType(string Name, IReadOnlyList<RvtSceneFamilyValue> Parameters)
{
    /// <summary>The instances of a type whose geometry is computed, each over a geometry of the scene or of
    /// <see cref="RvtSceneFamilyTypes.Geometries"/> and over elements of the scene; empty when the type shows no form. Null for
    /// the saved type, whose instances are those of the scene, for a type that is not computed, and for every type that
    /// <see cref="RvtSceneFamilyTypes.Program"/> computes.</summary>
    public IReadOnlyList<SceneInstance>? Instances { get; init; }

    /// <summary>Why the type is not computed (<see cref="Meshes.ElementMeshes.ComputeFamilyType(RvtDocument, int, bool)"/>; <c>not-computed</c> when
    /// the meshes the scene was made from leave out one of its elements); null for the saved type and for a computed one.</summary>
    public RvtFamilyRefusal? Refusal { get; init; }
}

/// <summary>The types of the family of a family document. The scene itself holds the saved type only.</summary>
/// <param name="SavedIndex">The type the file was saved at, an index into <paramref name="Types"/>.</param>
/// <param name="Types">The types in stored order. The type Revit keeps without a name for a family without named types is
/// listed only when the file was saved at it.</param>
public sealed record RvtSceneFamilyTypes(int SavedIndex, IReadOnlyList<RvtSceneFamilyType> Types)
{
    /// <summary>The geometries of the computed types that are not equal to one of the scene, apart from those of the scene and
    /// with ids that follow theirs.</summary>
    public IReadOnlyList<SceneGeometry> Geometries { get; init; } = [];

    /// <summary>The materials of the computed types that the scene does not hold; with <see cref="Program"/>, those a type can
    /// have.</summary>
    public IReadOnlyList<SceneMaterial> Materials { get; init; } = [];

    /// <summary>The program that computes the types other than the saved one in a page, in place of their instances
    /// (<see cref="RvtSceneOptions.FamilyTypeProgram"/>); null otherwise, for a family listing the saved type only, and when no
    /// type is computed, which every other type then says. It numbers the types as <see cref="Types"/> lists them; its corners
    /// are metres of the scene and its elements and materials are named by their ids in the scene.</summary>
    public Meshes.RvtFamilyTypeProgram? Program { get; init; }
}

/// <summary>The types of the type catalogue of a family, in the order of its rows. The scene itself holds the saved type only,
/// and <see cref="RvtSceneResult.FamilyTypes"/> the stored types.</summary>
/// <param name="Types">One type for each row. A row that is not understood has no parameters and its refusal.</param>
public sealed record RvtSceneCatalogTypes(IReadOnlyList<RvtSceneFamilyType> Types)
{
    /// <summary>The geometries of the computed types that equal none of the scene and of
    /// <see cref="RvtSceneResult.FamilyTypes"/>, with ids that follow theirs.</summary>
    public IReadOnlyList<SceneGeometry> Geometries { get; init; } = [];

    /// <summary>The materials of the computed types that neither the scene nor <see cref="RvtSceneResult.FamilyTypes"/> holds.</summary>
    public IReadOnlyList<SceneMaterial> Materials { get; init; } = [];

    /// <summary>The program that computes the types in a page, in place of their instances
    /// (<see cref="RvtSceneOptions.FamilyTypeProgram"/>), numbering them as <see cref="Types"/> lists them; null otherwise and when
    /// no type is computed. Its elements are named by their ids in the scene or in <see cref="Elements"/>.</summary>
    public Meshes.RvtFamilyTypeProgram? Program { get; init; }

    /// <summary>The elements the computed types show that the scene does not hold, by id: an instance that every stored type hides
    /// is left out of the scene, and a row that turns it on gets it here. They have the facts of the element, without property
    /// sets, which the scene keeps for its own elements. The scene itself is not changed.</summary>
    public IReadOnlyList<SceneElement> Elements { get; init; } = [];
}
