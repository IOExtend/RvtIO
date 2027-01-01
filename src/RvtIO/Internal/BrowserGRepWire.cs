using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using RvtIO.Geometry.Meshing;
using RvtIO.Internal;
using RvtIO.Parsing;
using ParserArc = RvtIO.Internal.Arc;

namespace RvtIO;

internal sealed partial class BrowserGRepWire
{
    private readonly Dictionary<object, int> _written = new(ReferenceEqualityComparer.Instance);
    private readonly List<object?> _read = [];
    private readonly List<BrFace> _solidFaces = [];
    private readonly bool _sceneMeshFactsOnly;
    private readonly bool _compactPatches;
    internal bool SceneMeshFactsOnly => _sceneMeshFactsOnly;
    private static readonly BrFace EmptyMeshDetails = new() { SurfaceKind = SurfaceKind.Plane, Loops = [] };
    private GRepFace? _previousFace;
    private GRepData? _deferredQuantityRoot;
    private bool _keepArchiveExtras;
    private int _revolvedIndex;
    private Dictionary<int, Func<double, double[]>>? _writtenProfiles;
    private readonly IReadOnlyDictionary<int, Func<double, double[]>>? _archivedProfiles;
    private Dictionary<int, ExactSurface>? _writtenSurfaces;
    private readonly IReadOnlyDictionary<int, ExactSurface>? _archivedSurfaces;
    internal static readonly bool Reuse = Environment.GetEnvironmentVariable("IOEXTEND_PROBE_WIRE_ALLOC_CONTROL") != "1";
    internal static readonly bool UseBoundedCursor =
        Environment.GetEnvironmentVariable("IOEXTEND_PROBE_GREP_WIRE_CURSOR") == "1";
    private GeometryWireReader Reader { get; }
    private BinaryWriter Writer { get; }

    private sealed class UnsupportedShapeException : Exception;
    private static UnsupportedShapeException Unsupported => new();

    internal BrowserGRepWire(BinaryWriter? writer = null, BinaryReader? reader = null, bool sceneMeshFactsOnly = false,
        bool compactPatches = false)
    {
        (Writer, Reader) = (writer!, reader == null ? null! : new GeometryWireReader(reader));
        _sceneMeshFactsOnly = sceneMeshFactsOnly;
        _compactPatches = sceneMeshFactsOnly || compactPatches;
    }

    internal BrowserGRepWire(ReadOnlyMemory<byte> encoded, IReadOnlyDictionary<int, Func<double, double[]>>? archivedProfiles = null,
        IReadOnlyDictionary<int, ExactSurface>? archivedSurfaces = null)
        => (Writer, Reader, _archivedProfiles, _archivedSurfaces) = (null!, new GeometryWireReader(encoded), archivedProfiles, archivedSurfaces);

    internal void WriteSceneHeader(GRepData geometry)
    {
        // A preceding header can have overflowed the reply slot before TryWrite ran.
        _written.Clear();
        var rank = GRepBlockStore.Rank.From(geometry);
        Writer.Write(rank.VertexCount);
        Writer.Write(rank.FaceCount);
        Writer.Write(rank.Transformed);
        Writer.Write(rank.Angled);
        Writer.Write(rank.DetailConditional);
        Writer.Write(geometry.SymbolElemId);
        WriteDoubles(geometry.InstanceTransform);
        WriteDoubles(geometry.BoundingBox);
        Writer.Write(geometry.Instances.Count);
        foreach (var instance in geometry.Instances) WriteRef(instance, WriteGRepInstance);
    }

    internal (GRepData Geometry, GRepBlockStore.Rank Rank, int BodyOffset) ReadSceneHeader(int offset, int size, bool headerOnly = false)
    {
        Reader.BeginRecord(offset, size);
        _read.Clear();
        int vertices = Reader.ReadInt32(), faces = Reader.ReadInt32();
        bool transformed = Reader.ReadBoolean(), angled = Reader.ReadBoolean(), detailConditional = Reader.ReadBoolean();
        if (vertices < 0 || faces < 0) throw new InvalidDataException("Invalid scene geometry counts.");
        var geometry = new GRepData
        {
            HasDetailLevelAlternatives = detailConditional,
            SymbolElemId = Reader.ReadInt32(),
            InstanceTransform = ReadDoubles(),
            BoundingBox = ReadDoubles(),
        };
        int count = Reader.ReadInt32();
        if (count < 0 || count > Reader.Remaining / sizeof(int))
            throw new InvalidDataException("Incomplete scene geometry placements.");
        geometry.Instances = new List<GRepInstance>(count);
        for (int i = 0; i < count; i++)
            geometry.Instances.Add(ReadRef(ReadGRepInstance) ?? throw new InvalidDataException("Missing scene geometry placement."));
        if (headerOnly) Reader.EndRecord();
        else if (Reader.Remaining == 0) throw new InvalidDataException("Missing scene geometry body.");
        _read.Clear();
        return (geometry, new(vertices, faces, transformed, angled, count > 0) { DetailConditional = detailConditional }, Reader.Position);
    }

    internal void WritePendingHeader(GRepData geometry)
    {
        WriteSceneHeader(geometry);
        var references = GRepBlockStore.CaptureProjectReferences(geometry);
        Writer.Write(references.Elements.Length);
        foreach (int element in references.Elements) Writer.Write(element);
        Writer.Write(references.Styles.Length);
        foreach (uint style in references.Styles) Writer.Write(style);
    }

    internal (GRepData Geometry, GRepBlockStore.Rank Rank, GRepBlockStore.ProjectReferences References,
        int BodyOffset) ReadPendingHeader(int offset, int size)
    {
        var (geometry, rank, _) = ReadSceneHeader(offset, size);
        if (rank.FaceCount == 0) throw new InvalidDataException("Missing pending geometry faces.");

        int Count()
        {
            int count = Reader.ReadInt32();
            if (count < 0 || count > rank.FaceCount || count > Reader.Remaining / sizeof(int))
                throw new InvalidDataException("Invalid geometry reference count.");
            return count;
        }

        int elementCount = Count();
        int[] elements = elementCount == 0 ? [] : new int[elementCount];
        for (int i = 0; i < elements.Length; i++)
        {
            elements[i] = Reader.ReadInt32();
            if (elements[i] <= 0) throw new InvalidDataException("Invalid geometry material.");
        }
        int styleCount = Count();
        uint[] styles = styleCount == 0 ? [] : new uint[styleCount];
        for (int i = 0; i < styles.Length; i++)
        {
            styles[i] = Reader.ReadUInt32();
            if (styles[i] is 0 or > int.MaxValue) throw new InvalidDataException("Invalid geometry style.");
        }
        int body = Reader.Position;
        if (Reader.ReadInt32() != 1) throw new InvalidDataException("Missing geometry root.");
        return (geometry, rank, new(elements, styles), body);
    }

    // A scratch archive often restores thousands of small records. Borrow one
    // decoder exclusively, even when several placements are being built in parallel.
    internal sealed class ArchiveReader
    {
        private BrowserGRepWire? idle;

        internal GRepData Read(ReadOnlyMemory<byte> encoded)
        {
            var wire = Interlocked.Exchange(ref idle, null);
            if (wire == null) wire = new BrowserGRepWire(encoded);
            else wire.Reader.Buffer = encoded;

            // A failed read discards the decoder. Do not retain temporary scratch
            // bytes, decoded objects or unusually large reference tables between reads.
            var geometry = wire.ReadRecord(0, encoded.Length);
            if (((long)wire._read.Capacity + wire._solidFaces.Capacity) * IntPtr.Size <= PartitionChunks.Backing.CacheLimit)
            {
                wire.Reader.Buffer = default;
                wire._read.Clear();
                wire._solidFaces.Clear();
                wire._previousFace = null;
                Interlocked.CompareExchange(ref idle, wire, null);
            }
            return geometry;
        }
    }

    internal GRepData ReadRecord(int offset, int size)
    {
        Reader.BeginRecord(offset, size);
        var geometry = Read();
        Reader.EndRecord();
        return geometry;
    }

    internal bool TryWrite(GRepData value, bool allowDeferredRootQuantities = false)
        => TryWrite(value, allowDeferredRootQuantities, keepArchiveExtras: false, out _, out _);

    internal bool TryWriteArchive(GRepData value, bool allowDeferredRootQuantities,
        out Dictionary<int, Func<double, double[]>>? profiles, out Dictionary<int, ExactSurface>? surfaces)
        => TryWrite(value, allowDeferredRootQuantities, keepArchiveExtras: true, out profiles, out surfaces);

    private bool TryWrite(GRepData value, bool allowDeferredRootQuantities, bool keepArchiveExtras,
        out Dictionary<int, Func<double, double[]>>? profiles, out Dictionary<int, ExactSurface>? surfaces)
    {
        profiles = null;
        surfaces = null;
        _previousFace = null;
        _keepArchiveExtras = keepArchiveExtras;
        _revolvedIndex = 0;
        _deferredQuantityRoot = allowDeferredRootQuantities && value.CoarseQuantityAvailability == null ? value : null;
        _written.Clear();
        _solidFaces.Clear();
        try
        {
            WriteRef(value, WriteGRepData);
            // The face holds an edge to its containing solid, which in turn includes the
            // original face. Write these references after the constructible part of the graph.
            for (int i = 0; i < _solidFaces.Count; i++)
                WriteList(_solidFaces[i].Solid, face => WriteRef(face, WriteBrFace));
            profiles = _writtenProfiles;
            surfaces = _writtenSurfaces;
            return true;
        }
        catch (UnsupportedShapeException)
        {
            return false;
        }
        finally
        {
            _previousFace = null;
            _deferredQuantityRoot = null;
            _writtenProfiles = null;
            _writtenSurfaces = null;
            _written.Clear();
            _solidFaces.Clear();
        }
    }

    internal GRepData Read()
    {
        _revolvedIndex = 0;
        _read.Clear();
        _solidFaces.Clear();
        _previousFace = null;
        var value = ReadRef(ReadGRepData) ?? throw new InvalidDataException("Missing geometry.");
        for (int i = 0; i < _solidFaces.Count; i++)
            _solidFaces[i].Solid = ReadList(() => ReadRef(ReadBrFace)!);

        return value;
    }

    private bool BeginReference(object? value)
    {
        if (value == null)
        {
            Writer.Write(0);
            return false;
        }
        ref int id = ref CollectionsMarshal.GetValueRefOrAddDefault(_written, value, out bool known);
        if (known)
        {
            Writer.Write(-id);
            return false;
        }
        id = _written.Count;
        Writer.Write(id);
        return true;
    }

    private void WriteRef<T>(T? value, Action<T> write) where T : class
    {
        if (!BeginReference(value)) return;
        if (value is GRepFace { Surface: { } surface })
        {
            if (!_keepArchiveExtras) throw Unsupported;
            (_writtenSurfaces ??= []).Add(_written.Count - 1, surface);
        }
        write(value!);
    }

    private int BeginReadReference<T>(out T? value) where T : class
    {
        int tag = Reader.ReadInt32();
        value = null;
        if (tag == 0) return -1;
        if (tag < 0)
        {
            if (tag < -_read.Count || _read[-tag - 1] is not T existing)
                throw new InvalidDataException("Invalid geometry reference.");
            value = existing;
            return -1;
        }
        if (tag != _read.Count + 1) throw new InvalidDataException("Invalid geometry reference order.");
        _read.Add(null);
        return tag - 1;
    }

    private T? ReadRef<T>(Func<T> read) where T : class
    {
        int slot = BeginReadReference<T>(out var value);
        if (slot < 0) return value;
        value = read();
        if (_archivedSurfaces?.TryGetValue(slot, out var surface) == true && value is GRepFace face)
            face.Surface = surface;
        _read[slot] = value;
        return value;
    }

    // The shared empty envelope means that a face has no envelope storage. A separately
    // allocated zero-length array still needs its own identity in the decoded graph.
    private const int SharedEmptyArray = int.MinValue;

    // The same callbacks occur in every face of the record. Bind them once per
    // reader/writer instead of once per field (including absent fields).
    private Action<GRepFace>? _writeFace;
    private Func<GRepFace>? _readFace;
    private Action<double[]>? _writeCoordinates, _writePatchPoint;
    private Func<double[]>? _readCoordinates, _readPatchPoint;
    private Action<List<double[]>>? _writeRing;
    private Func<List<double[]>>? _readRing;
    private Action<ParserArc>? _writeArc, _writeArcReference;
    private Func<ParserArc>? _readArc, _readArcReference;

    private void WriteRing(List<double[]>? ring) => WriteList(ring, _writeCoordinates ??= WriteDoubles);
    private List<double[]>? ReadRing() => ReadList(_readCoordinates ??= () => ReadDoubles()!) as List<double[]>;
    private void WriteArcReference(ParserArc arc) => WriteRef(arc, _writeArc ??= WriteParserArc);
    private ParserArc ReadArcReference() => ReadRef(_readArc ??= ReadParserArc)!;

    // A tessellated face can have many patches. Keep the reference order for every
    // array and list: only omit fields already written with the same identity or bits.
    private static bool SamePatchSource(GRepFace a, GRepFace b) =>
        a.SourceFace == b.SourceFace && a.GeometryNode == b.GeometryNode && a.NodeOrder == b.NodeOrder
        && a.GeometryStyle == b.GeometryStyle && a.GInfoFlags == b.GInfoFlags && a.GInfoTag == b.GInfoTag
        && a.RenderStyleId == b.RenderStyleId && a.Orient == b.Orient
        && a.CurvedSurface == b.CurvedSurface && a.PlaneSurface == b.PlaneSurface
        && ReferenceEquals(a.SurfaceRegions, b.SurfaceRegions) && a.ExcludedFromTopPlan == b.ExcludedFromTopPlan
        && ReferenceEquals(a.ModelPattern, b.ModelPattern) && a.PolygonMesh == b.PolygonMesh && a.PolyMeshStyle == b.PolyMeshStyle
        && a.FileNormalZ.HasValue == b.FileNormalZ.HasValue
        && BitConverter.DoubleToInt64Bits(a.FileNormalZ.GetValueOrDefault()) == BitConverter.DoubleToInt64Bits(b.FileNormalZ.GetValueOrDefault())
        && ReferenceEquals(a.Envelope, b.Envelope) && ReferenceEquals(a.YVectorIfSet, b.YVectorIfSet)
        && ReferenceEquals(a.InnerLoopsIfSet, b.InnerLoopsIfSet) && ReferenceEquals(a.InnerVertices, b.InnerVertices)
        && ReferenceEquals(a.FirstSourceLoop, b.FirstSourceLoop) && ReferenceEquals(a.SourceLoops, b.SourceLoops)
        && ReferenceEquals(a.AlternativeOuterVertices, b.AlternativeOuterVertices)
        && ReferenceEquals(a.AnalyticCylinderOrigin, b.AnalyticCylinderOrigin)
        && ReferenceEquals(a.AnalyticCylinderAxis, b.AnalyticCylinderAxis)
        && ReferenceEquals(a.AnalyticCylinderReferenceDirection, b.AnalyticCylinderReferenceDirection)
        && BitConverter.DoubleToInt64Bits(a.AnalyticCylinderRadius) == BitConverter.DoubleToInt64Bits(b.AnalyticCylinderRadius)
        && ReferenceEquals(a.MeshEdgeBounds, b.MeshEdgeBounds)
        && ReferenceEquals(a.MeshPlaneEnvelopeCorners, b.MeshPlaneEnvelopeCorners)
        && ReferenceEquals(a.PlaneX, b.PlaneX) && ReferenceEquals(a.PlaneY, b.PlaneY)
        && ReferenceEquals(a.StoredPoints, b.StoredPoints)
        && a.QuadratureArea.HasValue == b.QuadratureArea.HasValue
        && BitConverter.DoubleToInt64Bits(a.QuadratureArea.GetValueOrDefault()) == BitConverter.DoubleToInt64Bits(b.QuadratureArea.GetValueOrDefault());

    // A freshly computed normal can use a new reference slot after the ring. Never
    // change the identity of an existing array, including an alias to a corner.
    private bool CanDeriveNormal(GRepFace face)
    {
        if (face.XVectorIfSet is not { Length: 3 } normal || face.Vertices is not { Count: >= 3 } ring
            || ReferenceEquals(normal, face.OriginIfSet) || _written.ContainsKey(normal)) return false;
        foreach (var point in ring)
            if (point is not { Length: 3 } || ReferenceEquals(point, normal)) return false;
        var (x, y, z, _) = GRepParserV2.NewellComponents(ring);
        return Equal(x, normal[0]) && Equal(y, normal[1]) && Equal(z, normal[2]);

        static bool Equal(double a, double b) => double.IsFinite(a)
            && BitConverter.DoubleToInt64Bits(a) == BitConverter.DoubleToInt64Bits(b);
    }

    private double[] ReadDerivedNormal(List<double[]>? ring)
    {
        if (ring is not { Count: >= 3 }) throw new InvalidDataException("Missing patch vertices.");
        foreach (var point in ring)
            if (point is not { Length: 3 }) throw new InvalidDataException("Invalid patch vertex.");
        var (x, y, z, _) = GRepParserV2.NewellComponents(ring);
        double[] normal = [x, y, z];
        _read.Add(normal);
        return normal;
    }

    // For short, new patch lists a single byte holds count + 1. Null is
    // zero. Shared lists, arrays and larger rings keep the full encoding.
    private void WritePatchList<T>(IReadOnlyList<T>? values, Action<T> write)
    {
        if (values == null)
        {
            Writer.Write((byte)0);
            return;
        }
        if (values is List<T> list && list.Count < byte.MaxValue - 1 && _written.TryAdd(list, _written.Count + 1))
        {
            Writer.Write((byte)(list.Count + 1));
            foreach (var item in CollectionsMarshal.AsSpan(list)) write(item);
            return;
        }
        Writer.Write(byte.MaxValue);
        WriteList(values, write);
    }

    private IReadOnlyList<T>? ReadPatchList<T>(Func<T> read)
    {
        int tag = Reader.ReadByte();
        if (tag == 0) return null;
        if (tag == byte.MaxValue) return ReadList(read);
        var list = new List<T>(tag - 1);
        int slot = _read.Count;
        _read.Add(null);
        for (int i = 1; i < tag; i++) list.Add(read());
        _read[slot] = list;
        return list;
    }

    // A new triple gets the next reference slot. Neighbouring patches usually
    // refer back to a recent slot. Other lengths use the general array codec.
    private const byte GeneralVector = 0, NewTriple = 1, DistantTriple = 2, RecentTriple = 3;

    private void WritePatchVector(double[]? value)
    {
        if (value is not { Length: 3 })
        {
            Writer.Write(GeneralVector);
            WriteDoubles(value);
            return;
        }

        ref int id = ref CollectionsMarshal.GetValueRefOrAddDefault(_written, value, out bool known);
        if (!known)
        {
            id = _written.Count;
            Writer.Write(NewTriple);
            Writer.Write(MemoryMarshal.AsBytes(value.AsSpan()));
            return;
        }

        int distance = _written.Count - id;
        if (distance <= byte.MaxValue - RecentTriple) Writer.Write((byte)(RecentTriple + distance));
        else
        {
            Writer.Write(DistantTriple);
            Writer.Write(id);
        }
    }

    private double[] ReadPatchVector()
    {
        byte tag = Reader.ReadByte();
        if (tag == GeneralVector) return ReadDoubles()!;
        if (tag == NewTriple)
        {
            var value = Reader.ReadDoubles(3);
            _read.Add(value);
            return value;
        }

        int id = tag == DistantTriple ? Reader.ReadInt32() : _read.Count - (tag - RecentTriple);
        if (id <= 0 || id > _read.Count || _read[id - 1] is not double[] { Length: 3 } existing)
            throw new InvalidDataException("Invalid geometry patch coordinate.");
        return existing;
    }

    private void WriteDoubles(double[]? values)
    {
        if (!BeginReference(values)) return;
        if (values!.Length == 0 && ReferenceEquals(values, Array.Empty<double>()))
        {
            Writer.Write(SharedEmptyArray);
            return;
        }
        Writer.Write(values.Length);
        Writer.Write(MemoryMarshal.AsBytes(values.AsSpan()));
    }

    private double[]? ReadDoubles()
    {
        if (!Reuse) return ReadRef(ReadNewDoubles);
        int slot = BeginReadReference<double[]>(out var value);
        if (slot < 0) return value;
        value = ReadNewDoubles();
        _read[slot] = value;
        return value;
    }

    private double[] ReadNewDoubles() => Reader.ReadDoubles();

    private sealed class GeometryWireReader
    {
        private readonly BinaryReader? _stream;
        internal ReadOnlyMemory<byte> Buffer;
        private int _position;
        private int _end;
        internal int Position => _position;
        internal int Remaining => _end - _position;

        internal GeometryWireReader(BinaryReader stream) => _stream = stream;
        internal GeometryWireReader(ReadOnlyMemory<byte> buffer) => Buffer = buffer;

        internal void BeginRecord(int offset, int count)
        {
            if ((uint)offset > (uint)Buffer.Length || (uint)count > (uint)(Buffer.Length - offset))
                throw new InvalidDataException("Incomplete geometry record.");
            _position = offset;
            _end = offset + count;
        }

        internal void EndRecord()
        {
            if (_position != _end) throw new InvalidDataException("Geometry record length differs.");
        }

        private ReadOnlySpan<byte> Take(int size)
        {
            if (size > _end - _position) throw new EndOfStreamException("Incomplete geometry record.");
            var bytes = Buffer.Span.Slice(_position, size);
            _position += size;
            return bytes;
        }

        internal byte ReadByte() => _stream?.ReadByte() ?? Take(1)[0];
        internal bool ReadBoolean() => _stream?.ReadBoolean() ?? Take(1)[0] != 0;
        internal ushort ReadUInt16() => _stream?.ReadUInt16() ?? BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
        internal int ReadInt32() => _stream?.ReadInt32() ?? BinaryPrimitives.ReadInt32LittleEndian(Take(4));
        internal uint ReadUInt32() => _stream?.ReadUInt32() ?? BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
        internal long ReadInt64() => _stream?.ReadInt64() ?? BinaryPrimitives.ReadInt64LittleEndian(Take(8));
        internal double ReadDouble() => _stream?.ReadDouble() ?? BinaryPrimitives.ReadDoubleLittleEndian(Take(8));

        // The bytes left to read, when they are known: a stream that cannot seek does not tell.
        private long Available => _stream == null ? _end - _position
            : _stream.BaseStream.CanSeek ? _stream.BaseStream.Length - _stream.BaseStream.Position : long.MaxValue;

        internal int ReadListCount()
        {
            int count = ReadInt32();
            // Each item takes at least one byte. Reject invalid counts before
            // allocation so the caller can replay a malformed worker record.
            if (count < 0 || count > Available)
                throw new InvalidDataException("Invalid geometry list count.");
            return count;
        }

        internal double[] ReadDoubles() => ReadDoubles(ReadInt32());

        internal double[] ReadDoubles(int count)
        {
            if (count == SharedEmptyArray) return Array.Empty<double>();
            if (count < 0) throw new InvalidDataException("Invalid geometry coordinate count.");
            if (_stream != null)
            {
                if (count > Available / sizeof(double)) throw new InvalidDataException("Invalid geometry coordinate count.");
                var streamed = new double[count];
                _stream.BaseStream.ReadExactly(MemoryMarshal.AsBytes(streamed.AsSpan()));
                return streamed;
            }
            if (count > (_end - _position) / sizeof(double))
                throw new EndOfStreamException("Incomplete geometry coordinates.");
            var bytes = Take(count * sizeof(double));
            var values = new double[count];
            bytes.CopyTo(MemoryMarshal.AsBytes(values.AsSpan()));
            return values;
        }
    }

    private void WriteNullable<T>(T? value, Action<T> write) where T : struct
    {
        Writer.Write(value.HasValue);
        if (value is { } item) write(item);
    }

    private T? ReadNullable<T>(Func<T> read) where T : struct => Reader.ReadBoolean() ? read() : null;

    private void WriteList<T>(IReadOnlyList<T>? values, Action<T> write)
    {
        if (!BeginReference(values)) return;
        Writer.Write(values is T[]);
        Writer.Write(values!.Count);
        if (values is List<T> list)
        {
            foreach (var item in CollectionsMarshal.AsSpan(list)) write(item);
        }
        else if (values is T[] array)
        {
            foreach (var item in array) write(item);
        }
        else
        {
            foreach (var item in values) write(item);
        }
    }

    private IReadOnlyList<T>? ReadList<T>(Func<T> read)
    {
        if (!Reuse) return ReadListWithDelegate(read);
        int slot = BeginReadReference<IReadOnlyList<T>>(out var value);
        if (slot < 0) return value;
        value = ReadNewList(read);
        _read[slot] = value;
        return value;
    }

    private IReadOnlyList<T>? ReadListWithDelegate<T>(Func<T> read) =>
        ReadRef<IReadOnlyList<T>>(() => ReadNewList(read));

    private IReadOnlyList<T> ReadNewList<T>(Func<T> read)
    {
        bool isArray = Reader.ReadBoolean();
        int count = Reader.ReadListCount();
        if (isArray)
        {
            var array = new T[count];
            for (int i = 0; i < count; i++) array[i] = read();
            return array;
        }
        var values = new List<T>(count);
        for (int i = 0; i < count; i++) values.Add(read());
        return values;
    }

    private void WriteSet<T>(IReadOnlySet<T>? values, Action<T> write)
    {
        if (!BeginReference(values)) return;
        Writer.Write(values!.Count);
        foreach (var item in values) write(item);
    }

    private IReadOnlySet<T>? ReadSet<T>(Func<T> read) => ReadRef<IReadOnlySet<T>>(() =>
    {
        int count = Reader.ReadListCount();
        var values = new HashSet<T>(count);
        for (int i = 0; i < count; i++) values.Add(read());
        return values;
    });

    private void WriteDictionary<TKey, TValue>(Dictionary<TKey, TValue>? values, Action<TKey> writeKey,
        Action<TValue> writeValue) where TKey : notnull
    {
        if (!BeginReference(values)) return;
        Writer.Write(values!.Count);
        foreach (var (key, value) in values)
        {
            writeKey(key);
            writeValue(value);
        }
    }

    private Dictionary<TKey, TValue>? ReadDictionary<TKey, TValue>(Func<TKey> readKey, Func<TValue> readValue)
        where TKey : notnull => ReadRef(() =>
    {
        int count = Reader.ReadListCount();
        var values = new Dictionary<TKey, TValue>(count);
        for (int i = 0; i < count; i++) values.Add(readKey(), readValue());
        return values;
    });
}
