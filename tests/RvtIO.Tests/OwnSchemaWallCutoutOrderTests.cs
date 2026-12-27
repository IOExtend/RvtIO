using RvtIO.Internal;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The cut-out steps of a wall of a file with its own layout, which stores the eight fields of a step in another order than
/// Revit 2022 does (the steps are read field by field in the order the file gives).</summary>
public class OwnSchemaWallCutoutOrderTests
{
    private static readonly string[] Order2022 =
    [
        "m_bCutSomething", "m_instId", "m_infillIdBefore", "m_infillIdAfter",
        "m_bIsTrueBoolean", "m_bUseUnattachedVoids", "m_removedWholeGeometry", "m_bIsTrueBooleanArr",
    ];

    private static readonly string[] OwnOrder =
    [
        "m_bIsTrueBoolean", "m_bUseUnattachedVoids", "m_removedWholeGeometry", "m_bIsTrueBooleanArr",
        "m_bCutSomething", "m_instId", "m_infillIdBefore", "m_infillIdAfter",
    ];

    private static SchemaDocument Shipped()
    {
        using var stream = typeof(RvtFileReader).Assembly.GetManifestResourceStream("RvtIO.Resources.r22_schemas.json")!;
        return TfSchemaReader.ReadShipped2022(stream);
    }

    /// <summary>The shipped schema with the fields of the step base class (1793) stored in <paramref name="order"/>.</summary>
    private static FileLayout Layout(string[] order)
    {
        var shipped = Shipped();
        var own = new SchemaDocument
        {
            Classes = [.. shipped.Classes.Select(c => c.Id != 1793 ? c
                : c with { Fields = [.. order.Select(name => c.Fields.Single(field => field.Name == name))] })],
        };
        return new FileLayout(own, shipped, 4);
    }

    /// <summary>A wall of three cut-out steps (two for the instance 600, one for 700), each stored with its fields in <paramref name="order"/>.</summary>
    private static byte[] Block(string[] order)
    {
        var (root, offsets) = WallGeometryPhaseTests.Block(3524);
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(root.AsSpan(0, offsets["list"]));
        for (int phase = 0; phase < 6; phase++)
        {
            writer.Write(phase == 3 ? 3 : 0);
            if (phase != 3) continue;
            for (int index = 0; index < 3; index++) { writer.Write(uint.MaxValue); writer.Write((ushort)4137); }
        }
        writer.Write(root.AsSpan(offsets["list"] + 24, offsets["list-end"] - offsets["list"] - 24));
        for (int index = 0; index < 3; index++)
        {
            writer.Write(new byte[16]); writer.Write(900 + index);
            writer.Write(133); writer.Write(0); writer.Write(2u);
            foreach (string name in order)
                switch (name)
                {
                    case "m_bCutSomething": writer.Write(index == 2 ? 0 : 1); break;
                    case "m_instId": writer.Write(index == 1 ? 700 : 600); break;
                    case "m_infillIdBefore": case "m_infillIdAfter": writer.Write(-1); break;
                    case "m_bIsTrueBoolean": writer.Write(index == 2 ? (byte)0 : (byte)1); break;
                    case "m_bUseUnattachedVoids": writer.Write(index == 2 ? (byte)1 : (byte)0); break;
                    case "m_removedWholeGeometry": writer.Write((byte)1); break;
                    default: writer.Write(3u); writer.Write(new byte[] { 1, 0, 1 }); break;
                }
        }
        writer.Write(0u);
        byte[] bytes = stream.ToArray();
        uint size = (uint)bytes.Length - 16;
        BitConverter.GetBytes(size).CopyTo(bytes, 8);
        BitConverter.GetBytes(size).CopyTo(bytes, bytes.Length - 4);
        return bytes;
    }

    private static List<TfBlockDeserializer.OwnWallCutoutStep> Read(string[] order)
    {
        using var scope = TfBlockDeserializer.UseFile(Layout(order), null);
        byte[] bytes = Block(order);
        var steps = TfBlockDeserializer.ExtractOwnWallCutoutSteps(bytes, 0, BitConverter.ToUInt32(bytes, 8), 3524, out var failure);
        Assert.Null(failure);
        return Assert.IsType<List<TfBlockDeserializer.OwnWallCutoutStep>>(steps);
    }

    [Theory]
    [InlineData(true)]
    // the layout of Revit 2022 read through a view is the same as without one
    [InlineData(false)]
    public void Steps_AreReadInTheOrderTheFileStoresTheirFields(bool ownOrder)
    {
        string[] order = ownOrder ? OwnOrder : Order2022;

        var steps = Read(order);

        Assert.Equal(new[] { 600, 700, 600 }, steps.Select(step => step.InstanceId));
        Assert.Equal(new[] { 1, 1, 0 }, steps.Select(step => step.CutSomething));
        Assert.Equal(new[] { -1, -1, -1 }, steps.Select(step => step.InfillBefore));
        Assert.Equal(new[] { -1, -1, -1 }, steps.Select(step => step.InfillAfter));
        Assert.Equal(new byte[] { 1, 1, 0 }, steps.Select(step => step.IsTrueBoolean));
        Assert.Equal(new byte[] { 0, 0, 1 }, steps.Select(step => step.UseUnattachedVoids));
        Assert.All(steps, step => Assert.Equal(1, step.RemovedWholeGeometry));
        Assert.All(steps, step => Assert.Equal(new byte[] { 1, 0, 1 }, step.TrueBooleanArray));
        Assert.Same(steps[2], TfBlockDeserializer.FindOwnWallCutoutStep(steps, 600));
    }
}
