using RvtIO.Families;
using RvtIO.Meshes;
using RvtIO.Model;
using Xunit;
using static RvtIO.Tests.Families.SyntheticLoadedProfile;
using static RvtIO.Tests.Families.SyntheticSweep;

namespace RvtIO.Tests.Families;

// A loaded profile family whose formulas give a length of the profile from what the host drives: the formulas are calculated for
// each type of the host (FamilyProfileValues), and where they give the saved type what the file stores, the profile of every type
// is the one they give it, not the one of the saved type.
public class FamilyProfileValuesTests
{
    private static RvtFamilyType Type(string name, params (long Id, StorageType Storage, object? Value)[] values) =>
        new(name, [.. values.Select(value => new Parameter { Id = (int)value.Id, StorageType = value.Storage, Value = value.Value })]);

    private static RvtFamilyType Deep(double depth) =>
        Type($"depth {depth}", (Width, StorageType.Double, 2.0), (Height, StorageType.Double, 2.0), (Depth, StorageType.Double, depth));

    private static FamilyModel Model(FamilyLoadedFormulas? formulas = null) => Built(Swept(Formulated(formulas)));

    private static long Own(FamilyModel model) => Assert.Single(Assert.Single(model.ProfileFormulas).Synthetic).Value;

    private static string? Show(RvtFamilyRefusal? refusal) => refusal == null ? null : $"{refusal.Code} {refusal.Detail}";

    [Fact]
    public void TheLengthOfEachTypeIsWhatTheFormulasGiveForWhatThatTypeGivesTheProfile()
    {
        var model = Model();

        var profile = FamilyProfileValues.Of(model, new(0, [Deep(0.2), Deep(0.4), Deep(0.8)]));

        Assert.Equal([0.25, 0.5, 1.0], profile.Values.Select(values => values[Own(model)]));
        Assert.All(profile.Refusals, Assert.Null);
        Assert.Equal(Sweep, Assert.Single(profile.Lifted).SweepId);
    }

    [Fact]
    public void ATypeTheFormulasRefuseIsRefusedAndTheOthersAreCalculated()
    {
        var model = Model(new((given, _) =>
        {
            double inside = given(Inside)!.Value;
            if (inside > 0.5) return (null, new RvtFamilyRefusal("underdetermined", "row"));
            return (new Dictionary<long, double> { [Inside] = inside, [Thickness] = inside * 1.25 }, null);
        }, new HashSet<long>()));

        var profile = FamilyProfileValues.Of(model, new(0, [Deep(0.2), Deep(0.9), Deep(0.4)]));

        Assert.Equal([null, "underdetermined row", null], profile.Refusals.Select(Show));
        Assert.Empty(profile.Values[1]);
        Assert.Equal(0.5, profile.Values[2][Own(model)]);
        Assert.Single(profile.Lifted);
    }

    // Formulas that do not give the saved type what the file stores for it are not Revit's, or not read right: no type is
    // calculated, each has the length the file stores, and the plane stays held as saved.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FormulasThatDoNotGiveTheSavedTypeWhatTheFileStoresAreNotCalculated(bool refused)
    {
        var model = Model(new((given, _) =>
        {
            double inside = given(Inside)!.Value;
            if (refused) return (null, new RvtFamilyRefusal("underdetermined", "row"));
            return (new Dictionary<long, double> { [Inside] = inside, [Thickness] = inside * 2 }, null);
        }, new HashSet<long>()));

        var profile = FamilyProfileValues.Of(model, new(0, [Deep(0.2), Deep(0.4)]));

        Assert.All(profile.Values, values => Assert.Equal(0.25, values[Own(model)]));
        Assert.All(profile.Refusals, Assert.Null);
        Assert.Empty(profile.Lifted);
    }

    // The symbol of the profile may hold a number for a parameter the host drives that is not the one the host gives it: the
    // type gives that parameter, so only what the formulas calculate has to be what the file stores.
    [Fact]
    public void TheNumberTheSymbolHoldsForAParameterTheHostDrivesIsNotCompared()
    {
        var model = Model(new((given, _) => (new Dictionary<long, double> { [Inside] = given(Inside)!.Value, [Thickness] = 0.25 }, null),
            new HashSet<long>()));
        Assert.NotEqual(0.4, Assert.Single(model.ProfileFormulas).Values[Inside]);

        var profile = FamilyProfileValues.Of(model, new(0, [Deep(0.4)]));

        Assert.Single(profile.Lifted);
    }

    // The host drives a parameter that has a formula of its own (a slope and the angle of that slope), and the profile has a length
    // that formulas give: the length is calculated, and a type in which the formula and the host give two numbers is refused.
    [Fact]
    public void AFormulaOfAParameterTheHostDrivesHasToGiveWhatTheHostDoes()
    {
        const long Angle = 400;
        var formulas = new FamilyLoadedFormulas((given, _) => (new Dictionary<long, double>
        {
            [Inside] = given(Inside)!.Value, [Thickness] = given(Inside)!.Value * 1.25, [Angle] = given(Inside)!.Value * 10,
        }, null), new HashSet<long>());
        var profile = Formulated(formulas);
        var model = Built(Swept(profile with
        {
            Parameters = new Dictionary<long, long>(profile.Parameters) { [Angle] = Height },
            Records = profile.Records with { FormulaParameterIds = new HashSet<long> { Thickness, Angle } },
        }));

        var values = FamilyProfileValues.Of(model, new(0, [Deep(0.2), Deep(0.4)]));

        Assert.Equal(0.25, values.Values[0][Own(model)]);
        Assert.Equal([null, $"unsupported-construct formula of the profile does not give what the host drives {Angle}"], values.Refusals.Select(Show));
    }

    [Fact]
    public void ATypeThatGivesAHostParameterNeitherANumberNorATextIsRefused()
    {
        var model = Model();

        var profile = FamilyProfileValues.Of(model, new(0, [Deep(0.2), Type("none", (Width, StorageType.Double, 2.0))]));

        Assert.Equal([null, "underdetermined 105"], profile.Refusals.Select(Show));
    }

    // What the formulas are given: what the host drives is what the type gives, each of the others is the value the host holds
    // for it in the saved type, but none that the geometry of the profile measures.
    [Fact]
    public void WhatTheFormulasAreGivenIsWhatTheHostDrivesAndTheValuesTheHostHoldsForTheRest()
    {
        var seen = new List<(double? Inside, double? Thickness, double? Other)>();
        void Note(Func<long, double?> given, Func<long, string?> text) => seen.Add((given(Inside), given(Thickness), given(999)));

        FamilyProfileValues.Of(Model(Fourths(Note)), new(0, [Deep(0.2), Deep(0.4)]));
        FamilyProfileValues.Of(Model(Fourths(Note, new HashSet<long> { Thickness })), new(0, [Deep(0.2)]));

        Assert.Equal(new (double?, double?, double?)[] { (0.2, 0.25, null), (0.4, 0.25, null), (0.2, null, null) }, seen);
    }

    // A text the host gives, such as the key of a size table, is the input of the parameter of the profile it drives.
    [Fact]
    public void ATextTheHostGivesIsAnInputOfTheFormulas()
    {
        const long Key = 300, HostKey = 301;
        var formulas = new FamilyLoadedFormulas((given, text) => (new Dictionary<long, double>
        {
            [Inside] = given(Inside)!.Value, [Thickness] = text(Key) switch { "A" => 0.25, "B" => 0.5, _ => 9 },
        }, null), new HashSet<long>());
        var plain = Model(formulas);
        var formula = Assert.Single(plain.ProfileFormulas);
        var model = plain with
        {
            ProfileFormulas = [formula with { Parameters = new Dictionary<long, long>(formula.Parameters) { [Key] = HostKey } }],
        };
        RvtFamilyType Sized(string size) => Type(size, (Width, StorageType.Double, 2.0), (Height, StorageType.Double, 2.0),
            (Depth, StorageType.Double, 0.2), (HostKey, StorageType.String, size));

        var profile = FamilyProfileValues.Of(model, new(0, [Sized("A"), Sized("B")]));

        Assert.Equal([0.25, 0.5], profile.Values.Select(values => values[Own(model)]));
        Assert.Single(profile.Lifted);

        // With a formula of its own the text is not the one the host gives, and a text is not compared: the profile stays held.
        var formulated = model with
        {
            ProfileFormulas = [model.ProfileFormulas[0] with { Formulated = new HashSet<long> { Key } }],
        };

        Assert.Empty(FamilyProfileValues.Of(formulated, new(0, [Sized("A"), Sized("B")])).Lifted);
    }

    // The symbol of a family keeps a whole number apart from the others, whose place then holds zero.
    [Fact]
    public void AWholeNumberOfASymbolIsReadWhereItIsKept()
    {
        var symbol = new FamilySymbolRecord(1, 2, [], new Dictionary<int, FamilyLocalPlane>())
        {
            Values = new Dictionary<long, double> { [10] = 0, [11] = 2.5 }, Wholes = new Dictionary<long, long> { [10] = 3, [11] = 0 },
        };

        Assert.Equal(3, symbol.NumberOf(10, whole: true));
        Assert.Equal(2.5, symbol.NumberOf(11, whole: false));
    }

    [Fact]
    public void AModelWithoutFormulasOfAProfileNeedsNothing()
    {
        var model = Built(Swept(Rectangle()));

        var profile = FamilyProfileValues.Of(model, new(0, [Deep(0.2), Deep(0.4)]));

        Assert.All(profile.Values, Assert.Empty);
        Assert.All(profile.Refusals, Assert.Null);
        Assert.Empty(profile.Lifted);
        Assert.Same(model, profile.Release(model));
    }

    [Fact]
    public void TheValuesOfATypeAreItsNumbersAndTheLengthsCalculatedForIt()
    {
        var model = Model();
        var types = new RvtFamilyTypes(0, [Deep(0.2), Deep(0.4)]);
        var prepared = new FamilyPreparation(model, null, [], null) { ComputedValues = FamilyProfileValues.Of(model, types).Values };

        var values = ElementMeshes.ValuesIn(prepared, types, 1);

        Assert.Equal(0.4, values[Depth]);
        Assert.Equal(0.5, values[Own(model)]);
        Assert.Equal(0.4, ElementMeshes.ValuesIn(new FamilyPreparation(model, null, [], null), types, 1)[Depth]);
        Assert.DoesNotContain(Own(model), ElementMeshes.ValuesIn(new FamilyPreparation(model, null, [], null), types, 1).Keys);
    }

    // Once the types are calculated nothing of the profile is held as saved but what an offset or a turn that a parameter gives
    // holds: the hold of the sweep keeps those inputs only, and is gone where it has none.
    [Fact]
    public void OnlyTheHoldThatTheFormulasAloneMadeIsReleased()
    {
        var model = Model();
        var types = new RvtFamilyTypes(0, [Deep(0.2), Deep(0.4)]);
        var records = Swept(Formulated());
        records = records with
        {
            Associations = [.. records.Associations, new(Sweep, (long)BuiltIns.BuiltInParameter.PROFILE_OFFSET_X, 301)],
        };
        var both = Built(records);

        Assert.Empty(FamilyProfileValues.Of(model, types).Release(model).HeldPlanes);
        var kept = Assert.Single(FamilyProfileValues.Of(both, types).Release(both).HeldPlanes);
        Assert.Equal("profile of sweep 50", kept.Detail);
        Assert.Equal([301L], kept.Inputs);
        Assert.Equal([301L], Assert.Single(both.ProfileFormulas).Associated);
    }

    /// <summary>The rectangle whose thickness the host drives with its depth, a formula of the one length the profile is drawn with
    /// (<see cref="SyntheticLoadedProfile.Inside"/>); the thickness itself is measured by no dimension.</summary>
    private static FamilyLoadedProfile DrivenByTheFormula(FamilyLoadedFormulas? formulas = null)
    {
        var rectangle = Formulated(formulas);
        return rectangle with
        {
            Parameters = new Dictionary<long, long> { [Thickness] = Depth },
            Records = rectangle.Records with
            {
                Dimensions = [.. rectangle.Records.Dimensions.Select(dimension => dimension.Id == 34
                    ? SyntheticFamily.Linear(34, 1, 8, [(41, 0, -1), (43, 0, -1)], [1], [-1], [0.3]) : dimension)],
            },
        };
    }

    // The host drives a parameter that is a formula of the length the profile is drawn with: Revit drew the profile at the size
    // the host gives that parameter, so the length is the one the formula gives that size.
    [Fact]
    public void ALengthIsTheOneItsFormulaGivesWhatTheHostDrives()
    {
        var model = Built(Swept(DrivenByTheFormula()));
        var formula = Assert.Single(model.ProfileFormulas);
        Assert.True(formula.Inverse);

        var profile = FamilyProfileValues.Of(model, new(0, [Deep(0.25), Deep(0.5), Deep(1.0)]));

        Assert.Equal([0.2, 0.4, 0.8], profile.Values.Select(values => values[Own(model)]).Select(length => Math.Round(length, 12)));
        Assert.All(profile.Refusals, Assert.Null);
        Assert.Single(profile.Lifted);
    }

    // A formula that is no straight line of the length gives no size for what the host gives it: the profile stays as saved.
    [Fact]
    public void AFormulaThatIsNoStraightLineOfTheLengthIsNotFollowed()
    {
        var model = Built(Swept(DrivenByTheFormula(new((given, _) =>
        {
            double inside = given(Inside)!.Value;
            return (new Dictionary<long, double> { [Inside] = inside, [Thickness] = inside * inside * 6.25 }, null);
        }, new HashSet<long>()))));

        var profile = FamilyProfileValues.Of(model, new(0, [Deep(0.25), Deep(0.5)]));

        Assert.All(profile.Values, values => Assert.Equal(0.2, values[Own(model)]));
        Assert.Empty(profile.Lifted);
    }

    // A formula with a function or a comparison can give one size by two lengths, and the file does not say which of them Revit drew.
    [Fact]
    public void AFormulaThatMayBendIsNotFollowedHoweverStraightItLooks()
    {
        var model = Built(Swept(DrivenByTheFormula(Fourths() with { Bends = true })));

        var profile = FamilyProfileValues.Of(model, new(0, [Deep(0.25), Deep(0.5)]));

        Assert.All(profile.Values, values => Assert.Equal(0.2, values[Own(model)]));
        Assert.Empty(profile.Lifted);
    }

    // Straight at the first sizes it is tried at and bent between them: a type whose size falls on the bend is refused, not drawn
    // with a length that does not give that size.
    [Fact]
    public void ATypeWhoseSizeTheFormulaDoesNotGiveBackIsRefused()
    {
        var model = Built(Swept(DrivenByTheFormula(new((given, _) =>
        {
            double inside = given(Inside)!.Value;
            return (new Dictionary<long, double> { [Inside] = inside, [Thickness] = inside is > 0.3 and < 0.6 ? 0.5 : inside * 1.25 }, null);
        }, new HashSet<long>()))));

        var profile = FamilyProfileValues.Of(model, new(0, [Deep(0.25), Deep(0.7), Deep(1.0)]));

        Assert.Equal([null, "unsupported-construct", null], profile.Refusals.Select(refusal => refusal?.Code));
        Assert.Equal(0.8, profile.Values[2][Own(model)], 1e-12);
    }

    // The whole way from the document: the type the file was saved with and the others, computed each with the length its formulas
    // give, the same as the profile of the saved type with that length computed from the values (the page gets those).
    [Fact]
    public void TheTypesOfAFamilyWhoseProfileFormulasAreCalculatedAreComputedEachWithItsOwnLength()
    {
        var formulas = new FamilyLoadedFormulas((given, _) =>
        {
            double inside = given(Inside)!.Value;
            if (inside > 0.8) return (null, new RvtFamilyRefusal("underdetermined", "row"));
            return (new Dictionary<long, double> { [Inside] = inside, [Thickness] = inside * 1.25 }, null);
        }, new HashSet<long>());
        var records = Swept(Formulated(formulas));
        var model = Built(records);
        var sweep = Assert.Single(model.Sweeps);
        var geometry = new GeometryData();
        geometry.Faces.AddRange(FamilySweepBuilder.Faces(sweep, [.. model.Variables.Select(variable => variable.Stored)]));
        var info = new RevitFileInfo { IsStandaloneFamily = true };
        info.Elements.Add(new Element { Id = Sweep, UniqueId = "x" + Sweep, Geometry = geometry });
        info.Family = new FamilyData
        {
            Elements = [new(Sweep, "SweepElem", true, true, false, true, false)],
            Types = new(0, [Deep(0.2), Deep(0.4), Deep(0.9)]),
            Records = records,
        };
        var document = RvtDocument.FromInfo(info);
        double[] Positions(RvtFamilyTypeMeshes meshes) =>
            [.. meshes.Elements!.SelectMany(element => element.Meshes).SelectMany(mesh => mesh.Positions)];
        RvtFamilyTypeMeshes Reference(double depth, double thickness) => ElementMeshes.ComputeShape(
            FamilyTypeProgramTests.Prepared(model with { HeldPlanes = [] }), null,
            new Dictionary<long, double> { [Width] = 2, [Height] = 2, [Depth] = depth, [Own(model)] = thickness }, _ => 0, 0);

        var saved = ElementMeshes.ComputeFamilyType(document, 0);
        var deep = ElementMeshes.ComputeFamilyType(document, 1);
        var refused = ElementMeshes.ComputeFamilyType(document, 2);

        Assert.Null(saved.Refusal);
        Assert.Equal(Positions(Reference(0.2, 0.25)), Positions(saved));
        Assert.Null(deep.Refusal);
        Assert.Equal(Positions(Reference(0.4, 0.5)), Positions(deep));
        Assert.NotEqual(Positions(saved), Positions(deep));
        Assert.Equal("underdetermined row", Show(refused.Refusal));
    }
}