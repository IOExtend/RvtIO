using System.Collections;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using IOScene;
using RvtIO.Internal;
using RvtIO.Meshes;
using RvtIO.Model;
using RvtIO.Parsing;

namespace RvtIO.Scene;

/// <summary>Stores scene working data in seekable scratch while preserving the list contracts.</summary>
internal sealed class SceneMeshScratch
{
    private readonly PartitionChunks.Backing storage;
    private readonly GeometryFaceStore faces;
    private readonly ElementParameterArchive parameters;
    private readonly Func<int[], IReadOnlyList<int>> storeReferences;
    private readonly bool reuseSceneArrays;

    internal SceneMeshScratch(Stream stream, bool reuseSceneArrays = false)
    {
        storage = new(stream);
        faces = new(storage);
        parameters = new(storage);
        storeReferences = Store<int>;
        this.reuseSceneArrays = reuseSceneArrays;
    }

    internal void ArchiveGeometry(Element element)
    {
        faces.Archive(element);
        element.ArchiveReferences(storeReferences);
    }

    internal void ArchiveParameters(Element element) => parameters.Archive(element);

    internal void ArchiveExportGeometry(Element element) => faces.ArchiveForExport(element);

    internal long ReusedParameterCapacity => parameters.ReusedCapacity;
    internal long SavedParameterTextBytes => parameters.SavedTextBytes;

    internal IReadOnlyList<TriangleMesh> Store(IReadOnlyList<TriangleMesh> meshes)
    {
        MeshVector? origin = reuseSceneArrays && meshes.All(mesh => mesh.Normals.Length % 3 == 0)
            ? RvtSceneReader.LowestCorner(meshes) : null;
        var stored = new StoredMesh[meshes.Count];
        for (int i = 0; i < meshes.Count; i++)
        {
            var mesh = meshes[i];
            stored[i] = new(mesh.MaterialId, Store(mesh.Positions),
                origin == null ? Store(mesh.Normals) : null,
                origin != null ? Store(RvtSceneReader.SceneNormals(mesh.Normals)) : null,
                Store(mesh.Indices));
        }
        return new MeshList(stored, origin);
    }

    internal StoredArray<T> Store<T>(T[] values) where T : unmanaged
    {
        int pageSize = (64 * 1024) / Unsafe.SizeOf<T>();
        var pages = new List<PartitionChunks.Chunk>();
        for (int start = 0; start < values.Length;)
        {
            int length = Math.Min(values.Length - start, pageSize);
            pages.Add(storage.Add(MemoryMarshal.AsBytes(values.AsSpan(start, length))));
            start += length;
        }
        return new StoredArray<T>(storage, pages.ToArray(), values.Length, pageSize);
    }

    internal sealed class StoredArray<T>(PartitionChunks.Backing backing, PartitionChunks.Chunk[] pages,
        int count, int pageSize) : IReadOnlyList<T> where T : unmanaged
    {
        public int Count => count;

        public T this[int index]
        {
            get
            {
                if ((uint)index >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(index));
                return MemoryMarshal.Cast<byte, T>(backing.Read(pages[index / pageSize]))[index % pageSize];
            }
        }

        internal T[] ReadAll()
        {
            var result = new T[Count];
            for (int page = 0; page < pages.Length; page++)
                MemoryMarshal.Cast<byte, T>(backing.Read(pages[page])).CopyTo(result.AsSpan(page * pageSize));
            return result;
        }

        public IEnumerator<T> GetEnumerator()
        {
            foreach (var page in pages)
            {
                byte[] bytes = backing.Read(page);
                int length = bytes.Length / Unsafe.SizeOf<T>();
                for (int index = 0; index < length; index++)
                    yield return MemoryMarshal.Cast<byte, T>(bytes)[index];
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    internal readonly record struct StoredMesh(int Material, StoredArray<double> Positions, StoredArray<double>? Normals,
        StoredArray<Vector3d>? SceneNormals, StoredArray<int> Indices)
    {
        internal TriangleMesh Read() => new()
        {
            MaterialId = Material,
            Positions = Positions.ReadAll(),
            Normals = Normals?.ReadAll() ?? ReadSceneNormals(),
            Indices = Indices.ReadAll(),
        };

        private double[] ReadSceneNormals()
        {
            var vectors = SceneNormals!;
            var result = new double[vectors.Count * 3];
            int index = 0;
            foreach (var vector in vectors)
            {
                result[index++] = vector.X;
                result[index++] = vector.Y;
                result[index++] = vector.Z;
            }
            return result;
        }
    }

    internal sealed class MeshList(StoredMesh[] meshes, MeshVector? origin) : IReadOnlyList<TriangleMesh>
    {
        internal MeshVector? Origin => origin;
        internal IReadOnlyList<StoredMesh> StoredMeshes => meshes;
        public int Count => meshes.Length;
        public TriangleMesh this[int index] => meshes[index].Read();
        public IEnumerator<TriangleMesh> GetEnumerator() => meshes.Select(mesh => mesh.Read()).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
