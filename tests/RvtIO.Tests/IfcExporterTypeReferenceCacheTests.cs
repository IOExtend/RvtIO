using System.Reflection;
using RvtIO.Ifc;
using RvtIO.Internal;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests;

public class IfcExporterTypeReferenceCacheTests
{
    [Fact]
    public void Export_ReleasesTheKeptTypeReferences_WhenItEnds()
    {
        var exporter = new IfcExporter();
        int cachedWhileWriting = -1;
        var writer = new ObservingWriter(() => cachedWhileWriting = CachedTypes(exporter).Count);

        exporter.Export(Info(), writer);

        Assert.Equal(1, cachedWhileWriting);
        Assert.Empty(CachedTypes(exporter));
    }

    [Fact]
    public void Export_ReleasesTheKeptTypeReferences_WhenWritingFails()
    {
        var exporter = new IfcExporter();
        int cachedWhileWriting = -1;
        var writer = new ObservingWriter(() =>
        {
            cachedWhileWriting = CachedTypes(exporter).Count;
            throw new InvalidOperationException("write failed");
        });

        Assert.Throws<InvalidOperationException>(() => exporter.Export(Info(), writer));

        Assert.Equal(1, cachedWhileWriting);
        Assert.Empty(CachedTypes(exporter));
    }

    private static System.Collections.ICollection CachedTypes(IfcExporter exporter) =>
        (System.Collections.ICollection)typeof(IfcExporter)
            .GetField("_typeReferences", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(exporter)!;

    private static RevitFileInfo Info() => new() { Elements = [Type(500), Wall(100, 500)] };

    private static Element Type(int id)
    {
        var type = new Element
        {
            Id = id, CategoryId = -2000011, SerializedSystemTypeClassId = 512,
            SerializedHostTypeLayers = [new RawCompoundStructureLayer(BitConverter.DoubleToInt64Bits(0.25), 1, -1, 700, -1, 0, 1)],
            ValidatedHostTypeLayerSetName = "Basic Wall:Generic", ValidatedIfcTypeObjectName = "Basic Wall:Generic",
            Parameters = [Parameter("Reference", "Type reference", 10)],
        };
        return type;
    }

    private static Element Wall(int id, int typeId)
    {
        var wall = new Element { Id = id, CategoryId = -2000011, SerializedSystemTypeId = typeId };
        wall.IsDiscovered = true;
        wall.Category = "OST_Walls";
        wall.Name = $"Legacy {id}";
        wall.Parameters = [
            new Parameter { Id = -1012100, StorageType = StorageType.ElementId, Value = 3 },
            new Parameter
            {
                Id = -1002050, StorageType = StorageType.ElementId, Value = typeId,
                Definition = new Definition { Id = -1002050, Name = "ELEM_TYPE_PARAM" },
            },
        ];
        double[][] points = [[0, 0, 0], [4, 0, 0], [4, 3, 0], [0, 3, 0], [0, 0, 2], [4, 0, 2], [4, 3, 2], [0, 3, 2]];
        int[][] faces = [[0, 3, 2, 1], [4, 5, 6, 7], [0, 1, 5, 4], [1, 2, 6, 5], [2, 3, 7, 6], [3, 0, 4, 7]];
        wall.BoundingBox = [0, 0, 0, 4, 3, 2];
        wall.Geometry = new GeometryData
        {
            BoundingBox = wall.BoundingBox,
            Faces = faces.Select(indices => new GeoFace { OuterVertices = indices.Select(index => points[index]).ToList() }).ToList(),
            BrepSolids = [new GeoBrepSolid { IsClosed = true, FaceIndices = [0, 1, 2, 3, 4, 5] }],
        };
        return wall;
    }

    private static Parameter Parameter(string name, string? value, int id) =>
        new()
        {
            Id = id,
            Definition = new Definition { Id = id, Name = name },
            StorageType = StorageType.String,
            Value = value,
        };

    private sealed class ObservingWriter(Action onFirstWrite) : StringWriter
    {
        private bool _written;

        private void Observe()
        {
            if (_written) return;
            _written = true;
            onFirstWrite();
        }

        public override void Write(char value)
        {
            Observe();
            base.Write(value);
        }

        public override void Write(string? value)
        {
            Observe();
            base.Write(value);
        }

        public override void Write(ReadOnlySpan<char> buffer)
        {
            Observe();
            base.Write(buffer);
        }
    }
}
