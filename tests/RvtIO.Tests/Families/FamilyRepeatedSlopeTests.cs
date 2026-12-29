using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

// A second angle from the plane that holds the slope of a side, to a form no type draws whose sketch has that side, says
// nothing more: the form moves with its sketch, and the side already keeps the slope. The slanted trapezoid is held by angle 37
// from its side 42 to the front plane 5; the angle 38 names the form 80 in place of the side.
public class FamilyRepeatedSlopeTests
{
    private const int Form = 80, Sketch = 40;

    private static FamilyRecords Repeated(double? value = null, long? flags = null, bool otherReferrer = false)
    {
        var records = FamilyModelBuilderTests.SlopedTrapezoid(FamilySlantedDimensionTests.Depth, FamilyRules.LockedSegmentFlag);
        var first = Assert.Single(records.AngularDimensions!);
        return records with
        {
            UndrawnForms = new HashSet<int> { Form },
            AngularDimensions =
            [
                first, new(38, [new(Form, 0, -1), new(5, 0, -1)], -1, value ?? first.Value, first.Flags,
                    flags ?? first.SegmentFlags, false),
            ],
            Referrers =
            [
                .. records.Referrers, new(38, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", Form),
                new(38, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", 5),
                new(Sketch, "VarSketch", "SketchBase.m_userId", Form),
                .. otherReferrer ? new FamilyReferrer[] { new(39, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Form) } : [],
            ],
        };
    }

    private static string? Refusal(FamilyRecords records) => FamilyModelBuilder.Build(records).Refusal?.Code;

    [Fact]
    public void AnAngleToTheFormOfASketchThatRepeatsTheSlopeOfASideHoldsNothingMore() => Assert.Null(Refusal(Repeated()));

    // Another slope or another label is another fact: the angle is no repeat, and the form it moves is not placed by it.
    [Theory]
    [InlineData(0.5, null)]
    [InlineData(null, 12L)]
    public void AnAngleThatDiffersFromTheSlopeOfTheSideIsStillRefused(double? value, long? flags) =>
        Assert.NotNull(Refusal(Repeated(value is null ? null : Math.Atan(value.Value), flags)));

    // Something else names the form: dropping the angle could leave that placed by nothing.
    [Fact]
    public void AnAngleToAFormThatAnotherRelationNamesIsStillRefused() => Assert.NotNull(Refusal(Repeated(otherReferrer: true)));
}
