using System.Reflection;
using RvtIO.Internal;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests;

/// <summary>A face of a geometry block and a face of the document hold what few faces have in an object of their own, made when
/// the first of those fields is given a value. Nothing a reader or a writer of a face sees changes with that.</summary>
public class FaceLayoutTests
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    /// <summary>Every property of a face that can be written gives back the value it was given, and writing it changes no
    /// other property: none of them shares its place with another.</summary>
    [Theory]
    [InlineData(typeof(GRepFace))]
    [InlineData(typeof(GeoFace))]
    public void EveryPropertyOfAFace_GivesBackWhatItWasGiven_AndLeavesTheOthersAlone(Type type)
    {
        var properties = type.GetProperties(Any)
            .Where(property => property.CanRead && property.SetMethod != null && property.Name != "EqualityContract").ToList();
        Assert.True(properties.Count >= 28, $"{properties.Count} properties");
        foreach (var written in properties)
        {
            // a face that holds its rare fields already: the defaults a face makes when they are first read are made here, and stay
            object face = Activator.CreateInstance(type)!;
            var before = properties.ToDictionary(property => property.Name, property => property.GetValue(face));
            object value = Sample(written.PropertyType);

            written.SetValue(face, value);

            Same(value, written.GetValue(face), written.Name);
            foreach (var other in properties.Where(other => other != written))
                Same(before[other.Name], other.GetValue(face), $"{other.Name} after {written.Name}");

            // a face that nothing has read: the write is its first, and the other properties are those of a new face
            object first = Activator.CreateInstance(type)!;
            written.SetValue(first, value);
            Same(value, written.GetValue(first), written.Name + ", first write");
            foreach (var other in properties.Where(other => other != written))
                Alike(before[other.Name], other.GetValue(first), $"{other.Name} after the first write of {written.Name}");
        }

        static void Same(object? expected, object? actual, string what)
        {
            if (expected is null or ValueType) Assert.True(Equals(expected, actual), what);
            else Assert.True(ReferenceEquals(expected, actual), what);
        }

        // The defaults of two new faces: equal values, and arrays and lists of the same content.
        static void Alike(object? expected, object? actual, string what)
        {
            if (expected is double[] numbers) Assert.True(actual is double[] others && numbers.SequenceEqual(others), what);
            else if (expected is System.Collections.ICollection items) Assert.True(actual is System.Collections.ICollection others && items.Count == others.Count, what);
            else Assert.True(Equals(expected, actual), what);
        }
    }

    /// <summary>A face as the decoder makes most of them - a patch of a cylinder, with its polygon, its plane, its cylinder and
    /// its node - holds no object for the rare fields, also when those are given the values they have anyway. A planar face
    /// of the file holds one.</summary>
    [Fact]
    public void AFaceOfTheCommonKind_HoldsNoObjectForTheRareFields()
    {
        var patch = new GRepFace
        {
            RenderStyleId = 4, Origin = [0, 0, 0], XVector = [0, 0, 1], Vertices = [[0, 0, 0], [1, 0, 0], [0, 1, 0]],
            AnalyticCylinderOrigin = [0, 0, 0], AnalyticCylinderAxis = [0, 0, 1], AnalyticCylinderReferenceDirection = [1, 0, 0],
            AnalyticCylinderRadius = 2, MeshEdgeBounds = [0, 0, 1, 1], CurvedSurface = true, SourceFace = 7, GeometryNode = 1,
            NodeOrder = 3, GeometryStyle = 9, GInfoFlags = 1, GInfoTag = 2,
            Envelope = Array.Empty<double>(), InnerVertices = null, FirstSourceLoop = null, SourceLoops = null,
            AlternativeOuterVertices = null, MeshPlaneEnvelopeCorners = null, MeshArcs = null, QuadratureArea = null,
            FileNormalZ = null, PlaneX = null, PlaneY = null,
        };
        var planar = new GRepFace { Vertices = [[0, 0, 0], [1, 0, 0], [0, 1, 0]], PlaneSurface = true, PlaneX = [1, 0, 0], PlaneY = [0, 1, 0] };
        var placed = new GeoFace([0, 0, 0], [0, 0, 1])
        {
            OuterVertices = [[0, 0, 0], [1, 0, 0], [0, 1, 0]], RenderStyleId = 4, MeshEdgeBounds = [0, 0, 1, 1], CurvedSurface = true,
            SourceFace = 7, GeometryNode = 1, NodeOrder = 3, GeometryStyle = 9, GInfoFlags = 1,
            Envelope = null, Area = null, InnerLoops = null, InnerVertices = null, AlternativeOuterVertices = null,
            MeshPlaneEnvelopeCorners = null, MeshArcs = null, QuadratureArea = null, PlaneXAxis = null, PlaneYAxis = null,
            MeshMarker = 0, FirstSourceLoop = null, SourceLoops = null, NestedRenderStyleId = null, EdgeIndices = null,
        };
        // a face of a symbol placed in the model, as the builder makes it
        var ofASymbol = new GeoFace([], [], includePlaneAxes: false)
        {
            OuterVertices = [[0, 0, 0], [1, 0, 0], [0, 1, 0]], InnerVertices = null, Area = null, PlaneSurface = false, NestedRenderStyleId = 4,
            GeometryNode = 1, NodeOrder = 3, GeometryStyle = 9, MeshMarker = 7, QuadratureArea = null,
        };
        var withAHole = new GeoFace([0, 0, 0], [0, 0, 1]) { InnerVertices = [[[0, 0, 0]]] };

        Assert.Null(Rare(patch));
        Assert.NotNull(Rare(planar));
        Assert.Null(Rare(placed));
        Assert.Null(Rare(ofASymbol));
        Assert.Equal(7u, ofASymbol.MeshMarker);
        Assert.Equal(4, ofASymbol.NestedRenderStyleId);
        Assert.Null(Rare(new GeoFace()));
        Assert.NotNull(Rare(withAHole));
        // what a face without the object answers
        Assert.Same(Array.Empty<double>(), patch.Envelope);
        Assert.Null(patch.QuadratureArea);
        Assert.Null(placed.Area);
        Assert.Equal(0u, placed.MeshMarker);
        Assert.Null(Rare(patch));
        Assert.Null(Rare(placed));

        static object? Rare(object face) => face.GetType().GetField("_rare", Any)!.GetValue(face);
    }

    /// <summary>The copy a 'with' expression makes of a face of a block holds the values of the face, the same arrays and
    /// lists, and rare fields of its own: a value given to the copy is not given to the face.</summary>
    [Fact]
    public void ACopyOfAFaceOfABlock_HoldsTheSameValues_AndRareFieldsOfItsOwn()
    {
        List<double[]> loop = [[0, 0, 0], [1, 0, 0], [0, 1, 0]];
        var face = new GRepFace
        {
            RenderStyleId = 4, Origin = [1, 2, 3], XVector = [0, 0, 1], Vertices = loop, SourceFace = 7, GeometryNode = 2, NodeOrder = 5,
            GeometryStyle = 8, GInfoFlags = 1, GInfoTag = 6, PlaneSurface = true, FirstSourceLoop = loop, QuadratureArea = 3, FileNormalZ = 1,
            PlaneX = [1, 0, 0], MeshArcs = [],
        };

        // the defaults a face makes when they are first read: made before the copy, they are the copy's too
        _ = (face.YVector, face.InnerLoops);

        var copy = face with { SourceFace = 8 };

        Assert.Equal(8u, copy.SourceFace);
        Assert.Equal(7u, face.SourceFace);
        foreach (var property in typeof(GRepFace).GetProperties(Any).Where(property => property.SetMethod != null && property.Name != "SourceFace"))
        {
            object? expected = property.GetValue(face), actual = property.GetValue(copy);
            Assert.True(expected is null or ValueType ? Equals(expected, actual) : ReferenceEquals(expected, actual), property.Name);
        }
        copy.QuadratureArea = 9;
        copy.MeshArcs = null;
        Assert.Equal(3, face.QuadratureArea);
        Assert.NotNull(face.MeshArcs);
    }

    /// <summary>Two faces of a block are equal as two records of their fields: the same values, the same arrays and lists.
    /// A face whose rare field was given a value and then its default again equals a face that was never given one.</summary>
    [Fact]
    public void FacesOfABlock_AreEqualByTheirValuesAndTheIdentityOfTheirArrays()
    {
        List<double[]> loop = [[0, 0, 0], [1, 0, 0], [0, 1, 0]];
        double[] origin = [1, 2, 3], plane = [1, 0, 0];
        GRepFace Face() => new() { Origin = origin, Vertices = loop, SourceFace = 7, GInfoTag = 6, PlaneX = plane, QuadratureArea = 3 };

        Assert.Equal(Face(), Face());
        Assert.Equal(Face().GetHashCode(), Face().GetHashCode());
        Assert.NotEqual(Face(), Face() with { QuadratureArea = 4 });
        Assert.NotEqual(Face(), new GRepFace { Origin = [1, 2, 3], Vertices = loop, SourceFace = 7, GInfoTag = 6, PlaneX = plane, QuadratureArea = 3 });
        Assert.NotEqual(Face(), Face() with { GInfoTag = null });
        var given = new GRepFace { SourceFace = 7 };
        given.QuadratureArea = 3;
        given.QuadratureArea = null;
        Assert.Equal(new GRepFace { SourceFace = 7 }, given);
        Assert.Equal(new GRepFace { SourceFace = 7 }.GetHashCode(), given.GetHashCode());
    }

    /// <summary>The plane axes of a face of the document: a face made by a caller has zero axes of its own; a face made by the
    /// reader makes each when it is first read, the same array for every reader; a face made without plane axes has the
    /// empty array; and an axis that was given, null too, is the one a reader gets.</summary>
    [Fact]
    public void ThePlaneAxesOfAFaceOfTheDocument_AreMadeWhenFirstRead_OrGiven()
    {
        var made = new GeoFace();
        Assert.Equal(new double[3], made.XVector);
        Assert.Equal(new double[3], made.YVector);
        Assert.NotSame(made.XVector, made.YVector);
        Assert.Same(made.XVector, made.XVector);

        var read = new GeoFace([0, 0, 0], [0, 0, 1]);
        var axes = new double[32][];
        Parallel.For(0, axes.Length, new ParallelOptions { MaxDegreeOfParallelism = axes.Length }, reader => axes[reader] = read.XVector);
        Assert.Equal(new double[3], axes[0]);
        Assert.All(axes, axis => Assert.Same(axes[0], axis));
        Assert.Equal(new double[3], read.YVector);
        Assert.NotSame(read.XVector, read.YVector);
        Assert.Same(read.YVector, read.YVector);
        // an axis is no rare field: making one makes no object for those
        Assert.Null(typeof(GeoFace).GetField("_rare", Any)!.GetValue(read));

        var without = new GeoFace([0, 0, 0], [0, 0, 1], includePlaneAxes: false);
        Assert.Empty(without.XVector);
        Assert.Empty(without.YVector);
        Assert.Null(typeof(GeoFace).GetField("_rare", Any)!.GetValue(without));

        double[] x = [1, 0, 0];
        without.XVector = x;
        Assert.Same(x, without.XVector);
        Assert.Empty(without.YVector);
        read.YVector = null!;
        Assert.Null(read.YVector);
        Assert.Same(axes[0], read.XVector);
    }

    private static object Sample(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type == typeof(bool)) return true;
        if (type == typeof(int)) return 41;
        if (type == typeof(uint)) return 42u;
        if (type == typeof(long)) return 43L;
        if (type == typeof(double)) return 4.5;
        if (type == typeof(double[])) return new double[] { 1, 2, 3 };
        if (type == typeof(List<double[]>) || type == typeof(IReadOnlyList<double[]>)) return new List<double[]> { new double[] { 1, 2, 3 } };
        if (type == typeof(List<List<double[]>>) || type == typeof(IReadOnlyList<List<double[]>>)) return new List<List<double[]>> { new() };
        if (type == typeof(IReadOnlyList<Arc>)) return new Arc[] { new([0, 0, 0], [1, 0, 0], [0, 1, 0], 1, 0, 1) };
        if (type == typeof(List<int>)) return new List<int> { 1 };
        if (type == typeof(ModelFacePattern)) return new ModelFacePattern(5, [1, 2, 3], [1, 0, 0], [0, 1, 0]);
        if (type == typeof(List<SurfaceMaterialRegion>) || type == typeof(IReadOnlyList<SurfaceMaterialRegion>)) return new List<SurfaceMaterialRegion> { new(7, [[0, 0, 0]], []) };
        if (type == typeof(ExactSurface)) return ExactSurface.Cylinder([0, 0, 0], [1, 0, 0], [0, 1, 0], [0, 0, 1], 1)!;
        if (type == typeof(GeoFace)) return new GeoFace { OuterVertices = [[0, 0, 0], [1, 0, 0], [0, 1, 0]] };
        throw new InvalidOperationException($"no sample value for {type}");
    }
}
