using System.Text;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>
/// The point and saved values of a spot dimension and the length format default of a dimension type, as
/// <see cref="WideNativeParams.Build"/> takes them from the walk of a block with 64-bit ids, on hand-made blocks of a schema with the
/// class and field names of the Revit 2024 files: the facts the Revit 2022 walk keeps for <see cref="RvtFileReader.ReadSpotCoordinates"/>.
/// </summary>
public class WideSpotDimensionTests
{
    private const int FormatOptionsId = 1, DimensionStyleId = 2, SpotStyleId = 3, ValueId = 4, SegmentId = 5, DimensionId = 6, SpotId = 7,
        TextFieldsId = 8;

    private static SchemaField Field(string name, byte type, byte mods = 0, int? reference = null, int? fixedCount = null,
        List<SchemaField>? args = null) => new(name, type, mods, 0, fixedCount, reference, null, args);

    private static readonly WideNativeParams Params = new(new SchemaDocument
    {
        Classes =
        [
            new(FormatOptionsId, "FormatOptions", 0, 1, [Field("m_accuracy", 7), Field("m_bUseDefault", 1)], []),
            new(DimensionStyleId, "DimensionStyle", 0, 1, [Field("m_oLinFormatOptions", 14, 2)], []),
            new(SpotStyleId, "SpotElevationStyle", DimensionStyleId, 1, [], []),
            new(ValueId, "DimSegValue", 0, 1, [Field("m_value", 7), Field("m_oTextFields", 14, 1), Field("m_pDimSegValueBase", 14, 1)], []),
            new(SegmentId, "DimSegInfo", 0, 1, [Field("m_leaderVisibility", 4), Field("m_values", 14, 16, ValueId, 3)], []),
            new(DimensionId, "Dimension", 0, 1,
            [
                Field("m_refPnts", 13, 80, args: [Field("", 7, 16, fixedCount: 3)]),
                Field("m_ArrSegInfo", 14, 80, SegmentId),
            ], []),
            new(SpotId, "SpotElevation", DimensionId, 1, [], []),
            new(TextFieldsId, "DimSegValueTextFields", 0, 1, [], []),
        ],
    });

    private static TfBlockDeserializer.NativeParams Build(int classId, Action<BinaryWriter> body)
    {
        var stream = new MemoryStream();
        var w = new BinaryWriter(stream, Encoding.Unicode);
        w.Write((ushort)classId);
        body(w);
        var block = stream.ToArray();
        var walk = Params.Walker.Run(block, 0, block.Length, classId);
        Assert.True(walk.Exact, walk.Error);
        return Params.Build(walk, classId)!;
    }

    private static void Points(BinaryWriter w, params double[][] points)
    {
        w.Write((uint)points.Length);
        foreach (var point in points) foreach (double value in point) w.Write(value);
    }

    // one segment: its leader visibility and three values, each without a queued object unless textFields names the value that has one
    private static void Segment(BinaryWriter w, int leaderVisibility, double[] values, int textFields = -1)
    {
        w.Write(leaderVisibility);
        for (int i = 0; i < 3; i++)
        {
            w.Write(values[i]);
            if (i == textFields) { w.Write(5u); w.Write((ushort)TextFieldsId); }
            else w.Write(0u);
            w.Write(0u);
        }
    }

    private static TfBlockDeserializer.NativeParams Spot(int classId = SpotId, int points = 1, int leaderVisibility = 0, int textFields = -1) =>
        Build(classId, w =>
        {
            Points(w, Enumerable.Range(0, points).Select(i => new[] { 42.5 + i, 9.25, 0 }).ToArray());
            w.Write(2u);
            Segment(w, leaderVisibility, [0, 42.5, 9.25], textFields);
            Segment(w, 0, [7, 8, 9]);
        });

    [Fact]
    public void Build_KeepsThePointOfASpotDimensionAndTheThreeValuesOfItsFirstSegment()
    {
        var np = Spot();

        Assert.Equal([42.5, 9.25, 0], np.SpotPoint!);
        Assert.Equal([0, 42.5, 9.25], np.SpotValues);
        // the number of points is no field of the element: it would become the reference count of the dimension
        Assert.False(np.Fields.ContainsKey("m_refPnts#"));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1000, true)]
    [InlineData(-1, false)]
    [InlineData(1001, false)]
    public void Build_KeepsTheValuesOfASpotDimensionOnlyForALeaderVisibilityOfZeroToAThousand(int leaderVisibility, bool kept)
    {
        var np = Spot(leaderVisibility: leaderVisibility);

        Assert.NotNull(np.SpotPoint);
        Assert.Equal(kept, np.SpotValues != null);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void Build_LeavesOutTheValuesOfASpotDimensionWhenOneOfThemQueuedAnObject(int textFields)
    {
        var np = Spot(textFields: textFields);

        Assert.NotNull(np.SpotPoint);
        Assert.Null(np.SpotValues);
    }

    [Theory]
    [InlineData(SpotId, 0)]
    [InlineData(SpotId, 2)]
    [InlineData(DimensionId, 1)]
    public void Build_KeepsNoSpotOfAnotherClassOrOfADimensionThatDoesNotReferToOnePoint(int classId, int points)
    {
        var np = Spot(classId, points);

        Assert.Null(np.SpotPoint);
        Assert.Null(np.SpotValues);
    }

    [Theory]
    [InlineData(SpotStyleId, 1)]
    [InlineData(SpotStyleId, 0)]
    [InlineData(DimensionStyleId, 1)]
    public void Build_KeepsWhetherTheLengthFormatOfADimensionTypeUsesTheProjectDefault(int classId, int useDefault)
    {
        var np = Build(classId, w =>
        {
            w.Write(1u); w.Write((ushort)FormatOptionsId);
            w.Write(1 / 256d); w.Write((byte)useDefault);
        });

        Assert.Equal(useDefault, np.Fields["174:linearFormatUsesDefault"]);
    }

    [Fact]
    public void Build_KeepsNoLengthFormatDefaultOfADimensionTypeWithoutAFormat()
    {
        var np = Build(SpotStyleId, w => w.Write(0u));

        Assert.False(np.Fields.ContainsKey("174:linearFormatUsesDefault"));
    }
}
