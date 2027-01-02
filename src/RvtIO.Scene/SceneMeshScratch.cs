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
    private const int PageBytes = 64 * 1024;
    private readonly PartitionChunks.Backing storage;
    private readonly GeometryFaceStore faces;
    private readonly ElementParameterArchive parameters;
    private readonly Func<int[], IReadOnlyList<int>> storeReferences;
    private readonly bool reuseSceneArrays;
    private double[]? vectorComponents;
    private Vector3d[]? sceneVectors;

    internal SceneMeshScratch(Stream stream, bool reuseSceneArrays = false)
    {
        storage = new(stream);
        faces = new(storage);
        parameters = new(storage);
        storeReferences = Store<int>;
        this.reuseSceneArrays = reuseSceneArrays;
    }

    internal PartitionChunks.Backing Storage => storage;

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
        var origin = RvtSceneReader.LowestCorner(meshes);
        bool storeSceneNormals = reuseSceneArrays && meshes.All(mesh => mesh.Normals.Length % 3 == 0);
        var stored = new StoredMesh[meshes.Count];
        for (int i = 0; i < meshes.Count; i++)
        {
            var mesh = meshes[i];
            // Keep each XYZ triple on one page for the view in metres.
            stored[i] = new(mesh.MaterialId, Store(mesh.Positions, PageBytes / (3 * sizeof(double)) * 3),
                storeSceneNormals ? null : Store(mesh.Normals),
                storeSceneNormals ? StoreSceneNormals(mesh.Normals) : null,
                Store(mesh.Indices));
        }
        return new MeshList(stored, origin);
    }

    internal StoredArray<T> Store<T>(T[] values) where T : unmanaged =>
        Store(values, PageBytes / Unsafe.SizeOf<T>());

    private StoredArray<T> Store<T>(T[] values, int pageSize) where T : unmanaged
    {
        var pages = new List<PartitionChunks.Chunk>();
        for (int start = 0; start < values.Length;)
        {
            int length = Math.Min(values.Length - start, pageSize);
            pages.Add(storage.Add(MemoryMarshal.AsBytes(values.AsSpan(start, length))));
            start += length;
        }
        return new StoredArray<T>(storage, pages.ToArray(), values.Length, pageSize);
    }

    // Normals are already in scene coordinates. Keep a single paged copy for
    // mesh replay and the viewer without allocating a second mesh-sized array.
    private StoredArray<Vector3d> StoreSceneNormals(double[] values)
    {
        int count = values.Length / 3;
        int pageSize = PageBytes / Unsafe.SizeOf<Vector3d>();
        if (count == 0) return new(storage, [], 0, pageSize);
        var vectors = sceneVectors ??= new Vector3d[pageSize];
        var pages = new PartitionChunks.Chunk[(count + pageSize - 1) / pageSize];
        for (int page = 0; page < pages.Length; page++)
        {
            int start = page * pageSize;
            var output = vectors.AsSpan(0, Math.Min(count - start, pageSize));
            RvtSceneReader.CopyNormals(values.AsSpan(3 * start, 3 * output.Length), output);
            pages[page] = storage.Add(MemoryMarshal.AsBytes(output));
        }
        return new(storage, pages, count, pageSize);
    }

    internal IReadOnlyList<Vector3d> StoreSceneVectors(StoredArray<double> values, MeshVector? origin = null)
    {
        if (reuseSceneArrays && origin is { } local && values.PageSize % 3 == 0)
            return new RelativeVertices(values, local);

        int count = values.Count / 3;
        int pageSize = PageBytes / Unsafe.SizeOf<Vector3d>();
        if (count == 0) return Array.Empty<Vector3d>();

        var components = vectorComponents ??= new double[pageSize * 3];
        var vectors = sceneVectors ??= new Vector3d[pageSize];
        var pages = new PartitionChunks.Chunk[(count + pageSize - 1) / pageSize];
        for (int page = 0; page < pages.Length; page++)
        {
            int start = page * pageSize;
            int length = Math.Min(count - start, pageSize);
            values.CopyTo(start * 3, components.AsSpan(0, length * 3));
            if (origin is { } corner)
            {
                for (int i = 0; i < length; i++)
                    vectors[i] = RvtSceneReader.RelativeVertex(components, 3 * i, corner);
            }
            else
            {
                RvtSceneReader.CopyNormals(components, vectors.AsSpan(0, length));
            }
            pages[page] = storage.Add(MemoryMarshal.AsBytes(vectors.AsSpan(0, length)));
        }
        return new StoredArray<Vector3d>(storage, pages, count, pageSize);
    }

    internal abstract class ScratchList<T> : IReadOnlyList<T>, ICollection<T>
    {
        public abstract int Count { get; }
        public abstract T this[int index] { get; }
        public abstract IEnumerator<T> GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        protected abstract void CopyTo(Span<T> destination);

        // A caller that wants every element can copy page by page instead of enumerating one element at a time.
        bool ICollection<T>.IsReadOnly => true;
        void ICollection<T>.Add(T item) => throw new NotSupportedException();
        void ICollection<T>.Clear() => throw new NotSupportedException();
        bool ICollection<T>.Remove(T item) => throw new NotSupportedException();
        bool ICollection<T>.Contains(T item)
        {
            var comparer = EqualityComparer<T>.Default;
            foreach (var value in this)
                if (comparer.Equals(value, item)) return true;
            return false;
        }

        void ICollection<T>.CopyTo(T[] array, int arrayIndex)
        {
            ArgumentNullException.ThrowIfNull(array);
            ArgumentOutOfRangeException.ThrowIfNegative(arrayIndex);
            if (array.Length - arrayIndex < Count) throw new ArgumentException("The destination is too small.", nameof(array));
            CopyTo(array.AsSpan(arrayIndex, Count));
        }
    }

    // Replay needs the original feet. Convert directly into the consumer's buffer
    // instead of appending another set of position pages to the scratch stream.
    private sealed class RelativeVertices(StoredArray<double> values, MeshVector origin) : ScratchList<Vector3d>
    {
        public override int Count => values.Count / 3;

        public override Vector3d this[int index]
        {
            get
            {
                if ((uint)index >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(index));
                int offset = index * 3;
                var page = values.ReadPage(offset / values.PageSize);
                return RvtSceneReader.RelativeVertex(MemoryMarshal.Cast<byte, double>(page), offset % values.PageSize, origin);
            }
        }

        protected override void CopyTo(Span<Vector3d> destination)
        {
            for (int page = 0; !destination.IsEmpty; page++)
            {
                var raw = values.BorrowPage(page);
                int length = raw.Length / 3;
                for (int i = 0; i < length; i++)
                    destination[i] = RvtSceneReader.RelativeVertex(raw, i * 3, origin);
                destination = destination[length..];
            }
        }

        public override IEnumerator<Vector3d> GetEnumerator()
        {
            // A consumer can read another list between two yields. Keep a stable page.
            for (int page = 0, remaining = Count; remaining > 0; page++)
            {
                var bytes = values.ReadPage(page);
                int length = bytes.Length / (3 * sizeof(double));
                for (int i = 0; i < length; i++)
                    yield return RvtSceneReader.RelativeVertex(MemoryMarshal.Cast<byte, double>(bytes), i * 3, origin);
                remaining -= length;
            }
        }
    }

    internal sealed class StoredArray<T>(PartitionChunks.Backing backing, PartitionChunks.Chunk[] pages,
        int count, int pageSize) : ScratchList<T> where T : unmanaged
    {
        public override int Count => count;
        internal int PageSize => pageSize;
        internal byte[] ReadPage(int page) => backing.Read(pages[page]);
        internal ReadOnlySpan<T> BorrowPage(int page) => MemoryMarshal.Cast<byte, T>(backing.ReadTemporarily(pages[page]));
        protected override void CopyTo(Span<T> destination) => CopyTo(0, destination);

        public override T this[int index]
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

        internal void CopyTo(int start, Span<T> destination)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(start);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(destination.Length, count - start);
            while (!destination.IsEmpty)
            {
                int page = start / pageSize;
                int offset = start % pageSize;
                int length = Math.Min(destination.Length, pageSize - offset);
                backing.ReadSlice(pages[page], offset * Unsafe.SizeOf<T>(),
                    MemoryMarshal.AsBytes(destination[..length]));
                destination = destination[length..];
                start += length;
            }
        }

        public override IEnumerator<T> GetEnumerator()
        {
            foreach (var page in pages)
            {
                byte[] bytes = backing.Read(page);
                int length = bytes.Length / Unsafe.SizeOf<T>();
                for (int index = 0; index < length; index++)
                    yield return MemoryMarshal.Cast<byte, T>(bytes)[index];
            }
        }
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

    internal sealed class MeshList(StoredMesh[] meshes, MeshVector origin) : IReadOnlyList<TriangleMesh>
    {
        internal MeshVector Origin => origin;
        internal IReadOnlyList<StoredMesh> StoredMeshes => meshes;
        public int Count => meshes.Length;
        public TriangleMesh this[int index] => meshes[index].Read();
        public IEnumerator<TriangleMesh> GetEnumerator() => meshes.Select(mesh => mesh.Read()).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
