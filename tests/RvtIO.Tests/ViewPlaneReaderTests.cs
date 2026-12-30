using RvtIO.Parsing;
using Xunit;
using static RvtIO.Parsing.WideBlockWalker;

namespace RvtIO.Tests;

/// <summary>The plane of a view comes from the DBView fields of a file read by its own schema.</summary>
public class ViewPlaneReaderTests
{
    private static Walk ViewWalk(double scale, double[] horizontal, double[] origin, double[] vertical, double[] viewDirection,
        bool rootRead = true)
    {
        var walk = new Walk { RootRead = rootRead };
        void Add(string name, params double[] values)
        {
            for (int i = 0; i < values.Length; i++)
                walk.Captures.Add(new(AllItemsKeyPrefix + "DBView." + name + (values.Length > 1 ? "@" + i : ""),
                    CaptureKind.Real, 0, values[i], null, true, -1, "DBView", name));
        }
        Add("m_horzDir", horizontal);
        Add("m_origin", origin);
        Add("m_scale", scale);
        Add("m_vertDir", vertical);
        Add("m_viewDir", viewDirection);
        return walk;
    }

    [Fact]
    public void Read_OfAnAxisAlignedView_TakesTheDirectionAwayFromTheCamera()
    {
        // the stored vector points toward the camera; the horizontal axis follows from it and the vertical one
        var plane = ViewPlaneReader.Read(ViewWalk(0.02, [1, 0, 0], [1, 2, 3], [0, 0, 1], [0, -1, 0]));
        Assert.NotNull(plane);
        Assert.Equal([1d, 2d, 3d], plane.Value.Origin);
        Assert.Equal([0d, 1d, 0d], plane.Value.ViewDir);
        Assert.Equal([1d, 0d, 0d], plane.Value.Horiz);
        Assert.Equal([0d, 0d, 1d], plane.Value.Vert);
    }

    [Fact]
    public void Read_OfARotatedView_KeepsTheStoredAxes()
    {
        double s = Math.Sqrt(0.5);
        var plane = ViewPlaneReader.Read(ViewWalk(0.02, [s, s, 0], [0, 0, 0], [0, 0, 1], [-s, s, 0]));
        Assert.NotNull(plane);
        Assert.Equal([s, s, 0d], plane.Value.Horiz);
        Assert.Equal([-s, s, 0d], plane.Value.ViewDir);
    }

    [Fact]
    public void Read_OfABlockThatDidNotReadItsRoot_HasNoPlane()
    {
        Assert.Null(ViewPlaneReader.Read(ViewWalk(0.02, [1, 0, 0], [0, 0, 0], [0, 0, 1], [0, -1, 0], rootRead: false)));
    }

    [Fact]
    public void Read_OfAViewWithoutAScale_HasNoPlane()
    {
        var walk = ViewWalk(0.02, [1, 0, 0], [0, 0, 0], [0, 0, 1], [0, -1, 0]);
        walk.Captures.RemoveAll(capture => capture.Key.EndsWith("m_scale", StringComparison.Ordinal));
        Assert.Null(ViewPlaneReader.Read(walk));
    }

    [Fact]
    public void Read_OfAnAxisThatIsNotAUnitVector_HasNoPlane()
    {
        Assert.Null(ViewPlaneReader.Read(ViewWalk(0.02, [1, 0, 0], [0, 0, 0], [0, 0, 1], [0, -2, 0])));
    }
}
