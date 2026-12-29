using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

// The places to hold are found for the forms a type shows (C#), and the page is given them once for every form of the document:
// a form a type hides must neither add a hold nor take one away.
public class FamilyHoldHiddenFormTests
{
    private const long Inner = 100, Shown = 200;

    // The beam of FamilyHoldTests (0 the anchored centre, 1 and 2 the ends, 7 a plane 0.5 inside the left end, the form from 7 to
    // the right end) and a second form, shown only where Shown is not 0, that stands on a plane 8 nothing places.
    private static FamilyModel Beam(bool eightIsChecked)
    {
        var model = FamilySolverTests.Model(moreVariables: [new(-1, false), new(2, false)]);
        var first = model.Extrusions[0] with { Loops = [[new(7, 3, -1), new(2, 3, -1), new(2, 4, -1), new(7, 4, -1)]] };
        var second = model.Extrusions[0] with
        {
            ElementId = 21, VisibilityParameterId = Shown,
            Loops = [[new(8, 3, -1), new(0, 3, -1), new(0, 4, -1), new(8, 4, -1)]],
        };
        return model with
        {
            Equations = [model.Equations[0], new([new(7, 1), new(1, -1)], Inner, 1, 0, 12)],
            Extrusions = [first, second],
            HoldOrder = [new(1, true), new(8, eightIsChecked)],
        };
    }

    // The places are held for every form of the document, as the page has them: a type that hides the form with the place no one
    // may hold is refused with it, in C# as on the page (C# alone built it, holding for the shown form only).
    [Fact]
    public void ThePlacesToHoldAreThoseOfEveryFormOfTheDocument()
    {
        var codes = FamilyTypeProgramTests.AssertSame(FamilyTypeProgramTests.Prepared(Beam(eightIsChecked: false)),
            [(Inner, 0.5), (Shown, 0)], [(Inner, 0.8), (Shown, 0)], [(Inner, 0.8), (Shown, 1)]);

        Assert.Equal(["", "underdetermined", "underdetermined"], codes);
    }

    [Fact]
    public void ThePageHoldsForEveryFormWhenAllCanBeHeld()
    {
        var codes = FamilyTypeProgramTests.AssertSame(FamilyTypeProgramTests.Prepared(Beam(eightIsChecked: true)),
            [(Inner, 0.5), (Shown, 0)], [(Inner, 0.8), (Shown, 0)], [(Inner, 0.8), (Shown, 1)]);

        Assert.Equal(["", "", ""], codes);
    }
}
