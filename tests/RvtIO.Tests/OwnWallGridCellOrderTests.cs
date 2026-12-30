using RvtIO.Parsing;
using Xunit;
using static RvtIO.Tests.OwnLayoutTestSupport;

namespace RvtIO.Tests;

/// <summary>The cells of the grid a wall divides its face by are read in the field order of the class the file stores (CGCellContents):
/// Revit 2022 stores the tags first, a release of 64-bit identifiers the identifiers, whose width is the file's.</summary>
public class OwnWallGridCellOrderTests
{
    private static readonly string[] OrderOf2022 =
        ["m_edgeTags", "m_faceTag", "m_uGridline", "m_uGridline2", "m_vGridline", "m_vGridline2", "m_panelId"];

    // the half of a 64-bit identifier above the key: a reader that takes four bytes of it reads another value
    private const long High = 1L << 33;

    private static bool HasSchema() => (bool)Call("HasWallGridOwnTailSchema")!;

    // The tail of a wall step: driver, one cell, no edge map, no original edges. The cell is [u][v] and the fields in the given order.
    private static byte[] Tail(int width, string[] order, long u, long v)
    {
        byte[] Field(string name) => name switch
        {
            "m_edgeTags" => Bytes(U32(2), I32(41), I32(42)),
            "m_faceTag" => I32(7),
            "m_uGridline" => Id(width, High | 101),
            "m_uGridline2" => Id(width, High | 102),
            "m_vGridline" => Id(width, High | 103),
            "m_vGridline2" => Id(width, High | 104),
            "m_panelId" => Id(width, High | 105),
            _ => throw new ArgumentException(name),
        };
        return Bytes(I32(9), U32(1), I32((int)u), I32((int)v), Bytes([.. order.Select(Field)]), U32(uint.MaxValue), U32(uint.MaxValue));
    }

    private static TfBlockDeserializer.WallGridCell ReadCell(byte[] tail)
    {
        var cursor = Cursor(tail);
        var read = (TfBlockDeserializer.WallGridOwnTail)Call("ReadWallGridOwnTail", cursor, 0, 5)!;
        Assert.Equal(tail.Length, PositionOf(cursor));
        Assert.Equal(9, read.DriverId);
        return Assert.Single(read.Cells.Entries);
    }

    private static void AssertCell(TfBlockDeserializer.WallGridCell cell)
    {
        Assert.Equal((3, 4), (cell.U, cell.V));
        Assert.Equal([41, 42], cell.EdgeTags.Values);
        Assert.Equal((7, 101, 102, 103, 104, 105),
            (cell.FaceTag, cell.UGridline, cell.UGridline2, cell.VGridline, cell.VGridline2, cell.PanelId));
    }

    [Fact]
    public void AFileOfRevit2022HasTheTagsFirstAndFourByteIdentifiers()
    {
        Assert.True(HasSchema());
        AssertCell(ReadCell(Tail(4, OrderOf2022, 3, 4)));
    }

    [Fact]
    public void ACellOfAFileThatStoresTheIdentifiersBeforeTheTagsIsReadByItsOrder()
    {
        string[] order = ["m_panelId", "m_vGridline2", "m_vGridline", "m_uGridline2", "m_uGridline", "m_faceTag", "m_edgeTags"];
        var shipped = Shipped();
        var own = WithFields(shipped, 583, fields => InOrder(fields, order));
        using (UseFile(own, 8, shipped))
        {
            Assert.True(HasSchema());
            AssertCell(ReadCell(Tail(8, order, 3, 4)));
        }
    }

    [Fact]
    public void AClassThatLacksAFieldOrRepeatsOneIsNotAWallGridCell()
    {
        var shipped = Shipped();
        var lacking = WithFields(shipped, 583, fields => fields.Where(f => f.Name != "m_panelId"));
        var repeating = WithFields(shipped, 583, fields => InOrder(fields, [.. OrderOf2022.Take(6), "m_vGridline2"]));
        var misTyped = WithFields(shipped, 583, fields => fields.Select(f => f.Name == "m_faceTag" ? f with { Type = 14, Ref = 20 } : f));
        foreach (var own in new[] { lacking, repeating, misTyped })
            using (UseFile(own, 8, shipped))
                Assert.False(HasSchema());
    }
}
