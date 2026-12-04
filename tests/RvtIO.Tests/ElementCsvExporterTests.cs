using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json;
using Microsoft.VisualBasic.FileIO;
using RvtIO.BuiltIns;
using RvtIO.Csv;
using RvtIO.Gltf;
using RvtIO.Meshes;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests;

public class ElementCsvExporterTests
{
    [Fact]
    public void Export_WritesOneRecordPerElementWithGlbIdentitiesAndInvariantQuantities()
    {
        const string storedGuid = "3KMnWMoynDnh2x07HdzyEW";
        const string name = "Стена, \"A\"\r\nсекция";
        const string formulaLike = "  =1+2";
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            ElemTableIsExact = true,
            Elements =
            [
                new Element { Id = 5, IsBlockOnly = true },
                new Element { Id = 6, IsDiscovered = true },
                new Element { Id = 4, Name = formulaLike },
                new Element
                {
                    Id = 1,
                    UniqueId = "d45b1816-cbcc-4dc6-b0bb-007467f3c600-00000001",
                    CategoryId = (int)BuiltInCategory.OST_Walls,
                    TypeId = 4,
                    Parameters =
                    [
                        new Parameter
                        {
                            Id = (int)BuiltInParameter.ELEM_TYPE_PARAM,
                            Definition = new Definition { Name = "ELEM_TYPE_PARAM", Id = (int)BuiltInParameter.ELEM_TYPE_PARAM },
                            StorageType = StorageType.ElementId,
                            Value = 4,
                        },
                        new Parameter { Id = (int)BuiltInParameter.IFC_GUID, StorageType = StorageType.String, Value = storedGuid },
                        Quantity(BuiltInParameter.CURVE_ELEM_LENGTH, 2),
                        Quantity(BuiltInParameter.HOST_AREA_COMPUTED, 3),
                        Quantity(BuiltInParameter.HOST_VOLUME_COMPUTED, 4),
                    ],
                },
                new Element
                {
                    Id = 2,
                    UniqueId = "d45b1816-cbcc-4dc6-b0bb-007467f3c600-00000003",
                    CategoryId = (int)BuiltInCategory.OST_Rooms,
                    Parameters =
                    [
                        new Parameter { Id = (int)BuiltInParameter.IFC_GUID, StorageType = StorageType.String, Value = "invalid" },
                        Quantity(BuiltInParameter.CURVE_ELEM_LENGTH, 0),
                        Quantity(BuiltInParameter.ROOM_AREA, 5),
                        Quantity(BuiltInParameter.ROOM_VOLUME, 15),
                    ],
                },
                new Element
                {
                    Id = 3,
                    Name = name,
                    Parameters =
                    [
                        Quantity(BuiltInParameter.CURVE_ELEM_LENGTH, 9, approximate: true),
                        Quantity(BuiltInParameter.HOST_AREA_COMPUTED, 1e30),
                        Quantity(BuiltInParameter.HOST_VOLUME_COMPUTED, double.NaN),
                    ],
                },
                new Element { Id = 1, Name = "duplicate" },
            ],
        });
        var meshSet = new MeshSet
        {
            Elements = [new ElementMesh { ElementId = 1 }, new ElementMesh { ElementId = 2 }, new ElementMesh { ElementId = 3 }],
        };
        byte[] glb = GlbExporter.ExportToBytes(document, out _, meshes: meshSet);
        int jsonLength = BinaryPrimitives.ReadInt32LittleEndian(glb.AsSpan(12, 4));
        using var glbJson = JsonDocument.Parse(glb.AsMemory(20, jsonLength));

        string csv = TestFiles.Scratch("elements.csv");
        CultureInfo originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            Assert.Equal(4, ElementCsvExporter.Export(document, csv));
            Assert.True(File.ReadAllBytes(csv).AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }));
            using var parser = new TextFieldParser(csv) { TrimWhiteSpace = false };
            parser.SetDelimiters(",");
            Assert.Equal(new[] { "elementId", "uniqueId", "ifcGuid", "categoryId", "category", "name", "typeId", "typeName", "length_m", "area_m2", "volume_m3" },
                parser.ReadFields());
            var rows = new List<string[]>();
            while (!parser.EndOfData)
                rows.Add(parser.ReadFields()!);
            Assert.Equal(new[] { "1", "2", "3", "4" }, rows.Select(row => row[0]));
            Assert.Equal(name, rows[2][5]);
            Assert.Equal("4", rows[0][6]);
            Assert.Equal("'" + formulaLike, rows[0][7]);
            Assert.Equal("'" + formulaLike, rows[3][5]);
            Assert.Equal(storedGuid, rows[0][2]);
            Assert.NotEmpty(rows[1][2]);
            Assert.Equal(new[] { "", "" }, rows[2][1..3]);
            Assert.Equal("0.6096", rows[0][8]);
            Assert.Equal(0.27870912, double.Parse(rows[0][9], CultureInfo.InvariantCulture), 10);
            Assert.Equal(0.113267386368, double.Parse(rows[0][10], CultureInfo.InvariantCulture), 12);
            Assert.Equal("0", rows[1][8]);
            Assert.Equal(0.4645152, double.Parse(rows[1][9], CultureInfo.InvariantCulture), 10);
            Assert.Equal(0.42475269888, double.Parse(rows[1][10], CultureInfo.InvariantCulture), 12);
            Assert.Equal(new[] { "", "", "" }, rows[2][8..]);

            var nodes = glbJson.RootElement.GetProperty("nodes").EnumerateArray().ToArray();
            Assert.Equal(3, nodes.Length);
            foreach (var node in nodes)
            {
                var extras = node.GetProperty("extras");
                var row = rows[extras.GetProperty("elementId").GetInt32() - 1];
                Assert.Equal(extras.TryGetProperty("uniqueId", out var id) ? id.GetString() : "", row[1]);
                Assert.Equal(extras.TryGetProperty("ifcGuid", out var guid) ? guid.GetString() : "", row[2]);
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            File.Delete(csv);
        }
    }

    private static Parameter Quantity(BuiltInParameter id, double value, bool approximate = false) => new()
    {
        Id = (int)id,
        StorageType = StorageType.Double,
        Value = value,
        IsApproximate = approximate,
    };
}
