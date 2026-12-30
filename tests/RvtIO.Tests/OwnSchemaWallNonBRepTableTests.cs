using RvtIO.Internal;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The non-BRep table prefix of a wall of a file with its own layout: the tag and the flags of a node lie where the GInfo of the
/// file keeps them, and the class tag of an axis curve is the file's own number of the curve class.</summary>
public class OwnSchemaWallNonBRepTableTests
{
    private const int GLine = 1736, OwnGLine = 9000, GInfo = 1247;

    private static SchemaDocument Shipped()
    {
        using var stream = typeof(RvtFileReader).Assembly.GetManifestResourceStream("RvtIO.Resources.r22_schemas.json")!;
        return TfSchemaReader.ReadShipped2022(stream);
    }

    /// <summary>The shipped schema with the GInfo fields stored flags first, tag last and a field of its own behind them (20 bytes instead
    /// of 16), and the straight line class under a number of its own.</summary>
    private static FileLayout Layout()
    {
        var shipped = Shipped();
        string[] order = ["m_flags", "m_categoryId", "m_controlCommand", "m_tag"];
        int Renumber(int id) => id == GLine ? OwnGLine : id;
        SchemaField Refer(SchemaField field) => field with { Ref = field.Ref is int r ? Renumber(r) : null, Ref2 = field.Ref2 is int r2 ? Renumber(r2) : null };
        var own = new SchemaDocument
        {
            Classes = [.. shipped.Classes.Select(c => c with
            {
                Id = Renumber(c.Id),
                Base = Renumber(c.Base),
                Fields = [.. (c.Id == GInfo ? order.Select(name => c.Fields.Single(field => field.Name == name)).Append(new SchemaField("m_padding", 4, 0, 0, null, null, null, null)) : c.Fields).Select(Refer)],
            })],
        };
        return new FileLayout(own, shipped, 4);
    }

    /// <summary>A wall (class 3524) of one callback: the faces and the path curve of the reference step (4153), or the axis curve of the
    /// cell list (365). Every GInfo is written in the order of <see cref="Layout"/>.</summary>
    private static byte[] Block(ushort callback, int[] faceTags, int pathTag, int? axisTag, uint nodeFlags)
    {
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        var queue = new Queue<Action>();
        ushort curve = TfBlockDeserializer.FileTagOf(GLine);
        Assert.Equal(OwnGLine, curve);
        w.Write(100); w.Write(0u); w.Write(0u); w.Write((ushort)3524);
        foreach (var field in TfBlockDeserializer.SerializationFields(3524)!)
            if (field.Declaring == 37 && field.Name == "m_id") w.Write(100);
            else if (field.Declaring == 37 && field.Name == "m_docAccess") w.Write(1u);
            else if (field.Name == "m_geomSteps") Pointer(2086, () =>
            {
                for (int phase = 0; phase < 6; phase++)
                {
                    w.Write(phase == 0 ? 1u : 0u);
                    if (phase == 0)
                        Pointer(callback, () => { w.Write(new byte[16]); w.Write(77); w.Write(0); w.Write(0); w.Write(2u); });
                }
                w.Write(new byte[16]); w.Write(2u); w.Write(new byte[20]); w.Write(0); w.Write((byte)0);
            });
            else if (field.Name == "m_pGeomTable") Pointer(2087, () =>
            {
                w.Write(-1); w.Write(0); w.Write((byte)0); w.Write(4u);
                foreach (int id in new[] { 11, -2, int.MinValue, int.MaxValue }) w.Write(id);
                w.Write(0u); w.Write(0u); w.Write(0u);
            });
            else if (field.Name == "m_cellList") Pointer(653, () =>
            {
                w.Write(axisTag == null ? 0u : 1u);
                if (axisTag is int tag) Pointer(953, () => Pointer(curve, () => { Info(tag); w.Write(new byte[64]); }));
            });
            else if (field.Name == "m_pCurveDriver") Pointer(4040, () =>
            {
                foreach (var f in TfBlockDeserializer.SerializationFields(4040)!)
                    if (f.Name == "m_pCrv") Pointer(curve, () => { Info(pathTag); w.Write(new byte[64]); });
                    else Default(f);
            });
            else if (field.Name == "m_pRefFaces")
            {
                w.Write((uint)faceTags.Length);
                foreach (int tag in faceTags) Pointer(1589, () =>
                {
                    Info(tag); w.Write(0u); w.Write(0u); w.Write(0u); w.Write(0u);
                    w.Write(0); w.Write(0u); w.Write(0); w.Write(0u);
                }, 7u);
            }
            else Default(field);
        while (queue.TryDequeue(out var write)) write();
        w.Write(0u);
        var bytes = stream.ToArray();
        uint size = (uint)bytes.Length - 16;
        BitConverter.GetBytes(size).CopyTo(bytes, 8);
        BitConverter.GetBytes(size).CopyTo(bytes, bytes.Length - 4);
        return bytes;

        void Pointer(ushort cls, Action body, uint handle = uint.MaxValue) { w.Write(handle); w.Write(cls); queue.Enqueue(body); }
        // flags, category, control command, tag, padding
        void Info(int tag) { w.Write(nodeFlags); w.Write(-1); w.Write(0); w.Write(tag); w.Write(0); }
        void Default(TfBlockDeserializer.TfField f)
        {
            if (f.Mods >> 4 == 5) { w.Write(0u); return; }
            int count = f.Mods >> 4 == 1 ? f.Cnt!.Value : 1;
            for (int i = 0; i < count; i++) switch (f.Type)
            {
                case 1: case 2: case 3: w.Write((byte)0); break;
                case 4: case 5: case 6: w.Write(0); break;
                case 7: case 10: w.Write(0L); break;
                case 8: w.Write(0u); break;
                case 9: w.Write(new byte[16]); break;
                case 13: w.Write(new byte[(f.Cnt ?? 1) * 8]); break;
                case 14 when (f.Mods & 15) == 0 && f.Ref is not null and not 20:
                    foreach (var nested in TfBlockDeserializer.SerializationFields(f.Ref.Value)!) Default(nested); break;
                case 14: w.Write(f.Ref == 20 ? -1 : 0); break;
                default: throw new InvalidOperationException(f.Name);
            }
        }
    }

    private static TfBlockDeserializer.OwnWallNonBRepTablePrefix Read(Func<byte[]> block)
    {
        using var scope = TfBlockDeserializer.UseFile(Layout(), null);
        byte[] bytes = block();
        var value = TfBlockDeserializer.ExtractOwnWallNonBRepTablePrefix(bytes, 0, BitConverter.ToUInt32(bytes, 8), 3524, out var failure);
        Assert.Null(failure);
        return Assert.IsType<TfBlockDeserializer.OwnWallNonBRepTablePrefix>(value);
    }

    [Fact]
    public void Nodes_TakeTheirTagAndFlagsFromWhereTheGInfoOfTheFileKeepsThem()
    {
        var value = Read(() => Block(4153, faceTags: [0, 1], pathTag: 2, axisTag: null, nodeFlags: 0xAB));

        var callback = Assert.Single(value.Callbacks);
        Assert.Equal(new[] { 0, 1, 2 }, callback.Nodes.Select(node => node!.Tag));
        Assert.All(callback.Nodes, node => Assert.Equal(0xABu, node!.Flags));
        Assert.Equal(new ushort?[] { 1589, 1589, GLine }, callback.Nodes.Select(node => node?.ClassId));
        Assert.Equal(3, value.Slots.Count(slot => slot.Node != null));
    }

    [Fact]
    public void AxisCurve_IsRecognisedByTheNumberTheFileGivesItsClass()
    {
        var value = Read(() => Block(365, faceTags: [], pathTag: 0, axisTag: 2, nodeFlags: 4));

        var node = Assert.Single(Assert.Single(value.Callbacks).Nodes)!;
        Assert.Equal(GLine, node.ClassId);
        Assert.Equal(2, node.Tag);
        Assert.Equal(node, value.Slots[2].Node);
    }
}
