using RvtIO.Families;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>A measured parameter of a loaded family that no formula reads is given by no one and needed by no one.</summary>
public class FamilyMeasuredFormulaTests
{
    private const long Length = 1, Measured = 2, Twice = 3;

    private static FamilyFormulas Formulas(bool reads) => new(null!, new WideBlockWalker.Walk(), new Dictionary<long, FamilyFormulas.Row>
    {
        [Length] = new(Length, StorageType.Double, null, false, new(5)),
        [Measured] = new(Measured, StorageType.Double, null, true, new(5)),
        [Twice] = new(Twice, StorageType.Double, reads ? 0 : null, false, new(10)),
    }, []);

    [Fact]
    public void AMeasuredParameterThatIsReadByNothingIsLeftOut()
    {
        var (values, refusal) = Formulas(false).Evaluate(_ => null, skipMeasured: true);

        Assert.Null(refusal);
        Assert.Equal([Length, Twice], values!.Keys.Order());
        Assert.Null(Formulas(false).CheckStored());
    }

    [Fact]
    public void AMeasuredParameterThatIsGivenIsKept() =>
        Assert.Equal(7, Formulas(false).Evaluate(id => id == Measured ? 7 : null, skipMeasured: true).Values![Measured]);

    // Where the caller does not ask to leave it out, it is refused as before.
    [Fact]
    public void AMeasuredParameterIsStillRefusedElsewhere() =>
        Assert.Equal("underdetermined", Formulas(false).Evaluate(_ => null).Refusal!.Code);
}
