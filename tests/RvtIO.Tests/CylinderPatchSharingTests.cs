using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The patches a cylindrical Face is tessellated into point at one copy of its cylinder instead of holding a copy each.</summary>
public class CylinderPatchSharingTests
{
    private static readonly List<double[]> FirstQuad = [[1, 0, 0], [0, 1, 0], [0, 1, 2], [1, 0, 2]];
    private static readonly List<double[]> SecondQuad = [[0, 1, 0], [-1, 0, 0], [-1, 0, 2], [0, 1, 2]];

    [Fact]
    public void PatchesOfOneCylinderPointAtOneCopyOfItsOriginAxisAndReferenceDirection()
    {
        var surface = new GRepParserV2.SurfaceRec
        {
            Kind = GRepParserV2.SurfKind.Cylinder, O = [5, 6, 7], X = [1, 0, 0], Y = [0, 1, 0], Z = [0, 0, 1], R = -1,
        };
        var cylinder = GRepParserV2.AnalyticCylinder(surface);
        var first = GRepParserV2.CylindricalPatchFace(surface, cylinder, FirstQuad, [1, 1, 0]);
        var second = GRepParserV2.CylindricalPatchFace(surface, cylinder, SecondQuad, [-1, 1, 0]);

        Assert.Equal([5.0, 6, 7], first.AnalyticCylinderOrigin!);
        Assert.Equal([0.0, 0, 1], first.AnalyticCylinderAxis!);
        Assert.Equal([1.0, 0, 0], first.AnalyticCylinderReferenceDirection!);
        Assert.Equal(1, first.AnalyticCylinderRadius);
        Assert.Same(first.AnalyticCylinderOrigin, second.AnalyticCylinderOrigin);
        Assert.Same(first.AnalyticCylinderAxis, second.AnalyticCylinderAxis);
        Assert.Same(first.AnalyticCylinderReferenceDirection, second.AnalyticCylinderReferenceDirection);
        Assert.Equal(1, second.AnalyticCylinderRadius);
        // The copy belongs to the faces: the surface record of the parser stays its own.
        Assert.NotSame(surface.O, first.AnalyticCylinderOrigin);
        Assert.NotSame(surface.Z, first.AnalyticCylinderAxis);
        Assert.NotSame(surface.X, first.AnalyticCylinderReferenceDirection);
        // Each patch keeps its own polygon.
        Assert.Same(FirstQuad, first.Vertices);
        Assert.Same(SecondQuad, second.Vertices);
        Assert.True(first.CurvedSurface);
        Assert.NotEqual(first, second);
    }

    [Fact]
    public void PatchOfAConeHasNoAnalyticCylinder()
    {
        var surface = new GRepParserV2.SurfaceRec { Kind = GRepParserV2.SurfKind.Cone, R = 0.5 };
        var patch = GRepParserV2.CylindricalPatchFace(surface, GRepParserV2.AnalyticCylinder(surface), FirstQuad, [1, 1, 0]);

        Assert.Null(GRepParserV2.AnalyticCylinder(surface));
        Assert.Null(patch.AnalyticCylinderOrigin);
        Assert.Null(patch.AnalyticCylinderAxis);
        Assert.Null(patch.AnalyticCylinderReferenceDirection);
        Assert.Equal(0, patch.AnalyticCylinderRadius);
        Assert.True(patch.CurvedSurface);
    }

    /// <summary>The whole read of a real file: the patches of every cylindrical Face share the three arrays.</summary>
    [SkippableFact]
    public void Test2022_PatchesOfOneCylindricalFaceShareItsOriginAxisAndReferenceDirection()
    {
        var reader = new RvtFileReader();
        reader.Read(TestFiles.Find("Test_2022.rvt"));

        int tessellatedFaces = 0;
        foreach (var geometry in reader.LastParsingState!.GrepBlocks.Values)
            foreach (var patches in geometry.Faces.Where(face => face.AnalyticCylinderOrigin != null && face.SourceFace != 0)
                         .GroupBy(face => face.SourceFace))
            {
                var first = patches.First();
                if (patches.Count() > 1) tessellatedFaces++;
                Assert.Equal(3, first.AnalyticCylinderOrigin!.Length);
                Assert.All(patches, patch =>
                {
                    Assert.Same(first.AnalyticCylinderOrigin, patch.AnalyticCylinderOrigin);
                    Assert.Same(first.AnalyticCylinderAxis, patch.AnalyticCylinderAxis);
                    Assert.Same(first.AnalyticCylinderReferenceDirection, patch.AnalyticCylinderReferenceDirection);
                    Assert.Equal(first.AnalyticCylinderRadius, patch.AnalyticCylinderRadius);
                });
            }

        // The sample has cylinders that take more than one patch; without them the test would say nothing.
        Assert.True(tessellatedFaces > 0);
    }
}
