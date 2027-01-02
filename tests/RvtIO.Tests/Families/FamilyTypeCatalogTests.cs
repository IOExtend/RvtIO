using System.Text;
using RvtIO.BuiltIns;
using RvtIO.Families;
using RvtIO.Meshes;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>The type catalogue of a family: how its text is read, the types its rows give and what of them is refused.</summary>
public class FamilyTypeCatalogTests
{
    private const int Width = 101, Count = 102, Caption = 103, Material = 104, Picture = 105, Part = 106, Other = 107;
    private const int Comments = (int)BuiltInParameter.ALL_MODEL_TYPE_COMMENTS;
    private const int Materials = (int)BuiltInCategory.OST_Materials, Images = (int)BuiltInCategory.OST_RasterImages;
    private const double Millimetre = 1 / 304.8;

    internal static RvtFamilyTypes Types(params RvtFamilyType[] types)
    {
        var alike = types[0].Parameters.Select(parameter => (long)parameter.Id)
            .Where(id => types.All(type => type.Parameters.Any(item => item.Id == id
                && Equals(item.Value, types[0].Parameters.Single(first => first.Id == id).Value)))).ToHashSet();
        return new RvtFamilyTypes(0, types)
        {
            StoredAlike = alike,
            AlikeSaved = [.. types.Select(type => (IReadOnlySet<long>)type.Parameters
                .Where(item => Equals(item.Value, types[0].Parameters.Single(first => first.Id == item.Id).Value))
                .Select(item => (long)item.Id).ToHashSet())],
        };
    }

    private static readonly Element[] Elements =
    [
        new() { Id = 201, Name = "Steel", CategoryId = Materials },
        new() { Id = 202, Name = "Brass", CategoryId = Materials },
        new() { Id = 203, Name = "Twin", CategoryId = Materials },
        new() { Id = 204, Name = "Twin", CategoryId = Materials },
        new() { Id = 210, Name = "photo.png", CategoryId = Images },
        new() { Id = 220, Name = "Handle" },
        new() { Id = 221, Name = "Small", SymbolFamilyId = 220 },
        new() { Id = 222, Name = "Large", SymbolFamilyId = 220 },
    ];

    private static Parameter Value(int id, StorageType storage, object? value) => new() { Id = id, StorageType = storage, Value = value };

    private static RvtFamilyType Saved() => new("saved",
    [
        Value(Width, StorageType.Double, 10 * Millimetre), Value(Count, StorageType.Integer, 2),
        Value(Caption, StorageType.String, "old"), Value(Material, StorageType.ElementId, 201),
        Value(Picture, StorageType.ElementId, 210), Value(Part, StorageType.ElementId, 221),
        Value(Comments, StorageType.String, ""),
    ]);

    private static FamilyFormulas Declared(bool reporting = false, bool read = false)
    {
        var walk = new RvtIO.Parsing.WideBlockWalker.Walk();
        if (read) walk.Captures.Add(new("formula-reference", default, Width, 0, null, false, 0, "ParameterExpression", "formula-reference"));
        FamilyFormulas.Row Row(int id, StorageType storage, string name, string? spec = null) =>
            new(id, storage, null, reporting && id == Width, default) { Name = name, SpecType = spec };
        return new(null!, walk, new Dictionary<long, FamilyFormulas.Row>
        {
            [Width] = Row(Width, StorageType.Double, "Width", "autodesk.spec.aec:length-2.0.0"),
            [Count] = Row(Count, StorageType.Integer, "Count"),
            [Caption] = Row(Caption, StorageType.String, "Caption"),
            [Material] = Row(Material, StorageType.ElementId, "Finish"),
            [Picture] = Row(Picture, StorageType.ElementId, "Picture"),
            [Part] = Row(Part, StorageType.ElementId, "Part"),
        }, []);
    }

    private static FamilyTypeCatalog.Made Made(string catalogue, RvtFamilyTypes? types = null, FamilyFormulas? formulas = null,
        FamilyRecords? records = null)
    {
        var (table, error) = FamilyTypeCatalog.Parse(Encoding.UTF8.GetBytes(catalogue));
        Assert.Null(error);
        return FamilyTypeCatalog.Synthesize(table!, types ?? Types(Saved()), formulas ?? Declared(), Elements, records,
            id => (int)id, key => key);
    }

    private static object? Of(RvtCatalogType row, int parameter)
    {
        Assert.Null(row.Refusal);
        return row.Type!.Parameters.Single(item => item.Id == parameter).Value;
    }

    [Theory]
    [InlineData("utf-16")]
    [InlineData("utf-16BE")]
    [InlineData("utf-8 marked")]
    [InlineData("utf-8")]
    [InlineData("windows-1251")]
    public void TheTextIsReadByItsByteOrderMarkElseAsUtf8ElseAsCodePage1251(string written)
    {
        const string text = ",Ширина##LENGTH##MILLIMETERS\r\nМалый,5\r\n";
        var encoding = written switch
        {
            "utf-8 marked" => new UTF8Encoding(true),
            "utf-8" => new UTF8Encoding(false),
            "windows-1251" => CodePagesEncodingProvider.Instance.GetEncoding(1251)!,
            _ => Encoding.GetEncoding(written),
        };

        var (table, error) = FamilyTypeCatalog.Parse([.. encoding.GetPreamble(), .. encoding.GetBytes(text)]);

        Assert.Null(error);
        Assert.Equal("Ширина", Assert.Single(table!.Columns).Name);
        Assert.Equal("Малый", Assert.Single(table.Rows).Name);
        Assert.Equal(written == "windows-1251", table.EightBit);
    }

    [Theory]
    [InlineData(',')]
    [InlineData(';')]
    [InlineData('|')]
    public void TheHeaderStartsWithTheDelimiterAndCellsAreQuotedAsInCsv(char delimiter)
    {
        string text = $"{delimiter}A##other##{delimiter}B##Length##millimeters\n\n"
            + $"1\"\" pipe{delimiter}\"x{delimiter} \"\"y\"\"\"{delimiter}2\n{delimiter}{delimiter}\n\"a\"\"b\"{delimiter}{delimiter}3";

        var (table, error) = FamilyTypeCatalog.Parse(Encoding.UTF8.GetBytes(text));

        Assert.Null(error);
        Assert.Equal([("A", "OTHER", ""), ("B", "LENGTH", "MILLIMETERS")],
            table!.Columns.Select(column => (column.Name, column.Spec, column.Unit)));
        Assert.Equal(["1\" pipe", "a\"b"], table.Rows.Select(row => row.Name));
        Assert.Equal([$"x{delimiter} \"y\"", "2"], table.Rows[0].Cells);
        Assert.Equal(["", "3"], table.Rows[1].Cells);
    }

    [Theory]
    [InlineData("")]
    [InlineData("name,A##OTHER##\na,1")]
    [InlineData("\tA##OTHER##\n\t1")]
    [InlineData(",A\na,1")]
    [InlineData(",A##OTHER##\n")]
    [InlineData(",##OTHER##\na,1")]
    [InlineData(",A##OTHER##\n\"a,1")]
    [InlineData(",A##OTHER##\n\"a\"b,1")]
    public void ATextThatIsNoCatalogueIsNotRead(string text)
    {
        var (table, error) = FamilyTypeCatalog.Parse(Encoding.UTF8.GetBytes(text));

        Assert.Null(table);
        Assert.NotEmpty(error!);
    }

    [Theory]
    [InlineData("MILLIMETERS", 0.001 / 0.3048)]
    [InlineData("SQUARE_CENTIMETERS", 0.0001 / 0.09290304)]
    [InlineData("CENTIMETERS_TO_THE_FOURTH_POWER", 1e-8 / (0.09290304 * 0.09290304))]
    [InlineData("GENERAL", 1)]
    [InlineData("WATTS", 1 / 0.09290304)]
    [InlineData("VOLTS", 1 / 0.09290304)]
    [InlineData("AMPERES", 1)]
    [InlineData("PASCALS", 0.3048)]
    [InlineData("LITERS_PER_SECOND", 0.001 / 0.028316846592)]
    public void AUnitIsTheInternalUnitsOneOfItMakes(string unit, double factor) =>
        Assert.Equal(factor, FamilyTypeCatalog.Factor(unit)!.Value, factor * 1e-12);

    [Theory]
    [InlineData("autodesk.spec.aec:length-2.0.0", "LENGTH", true)]
    [InlineData("autodesk.spec.aec.hvac:ductSize-1.0.0", "HVAC_DUCT_SIZE", true)]
    [InlineData("autodesk.spec.aec.structural:sectionModulus-1.0.0", "SECTION_MODULUS", true)]
    [InlineData("autodesk.spec.aec.hvac:power-1.0.0", "ELECTRICAL_POWER", false)]
    [InlineData("autodesk.spec.aec:angle-1.0.0", "LENGTH", false)]
    public void AColumnTypeNamesTheSpecificationOfItsParameter(string spec, string column, bool names) =>
        Assert.Equal(names, FamilyTypeCatalog.SpecNames(spec, column));

    [Fact]
    public void ARowIsTheSavedTypeWithItsCellsOverIt()
    {
        var types = Types(Saved());
        var made = Made(",Width##LENGTH##MILLIMETERS,Count##OTHER##,Caption##OTHER##,Finish##OTHER##,Picture##OTHER##,Part##OTHER##,"
            + "Комментарии к типоразмеру##OTHER##\nnew,25.5,3,text,Brass,other.png,Handle : Large,note\nsame,10,2,old,Steel,photo.png,Handle : Small,", types);

        Assert.Null(made.Error);
        var row = made.Rows[0];
        Assert.Equal(25.5 * Millimetre, (double)Of(row, Width)!, 12);
        Assert.Equal(3, Of(row, Count));
        Assert.Equal("text", Of(row, Caption));
        Assert.Equal(202, Of(row, Material));
        // An image shapes nothing: the row does not say which element it is.
        Assert.Null(Of(row, Picture));
        Assert.Equal(222, Of(row, Part));
        Assert.Equal("note", Of(row, Comments));
        Assert.Equal(1, made.TypeIndex[0]);
        // What a row gives as the saved type holds it is that value itself.
        Assert.Equal("", Of(made.Rows[1], Comments));
        Assert.Same(types.Types[0].Parameters[0], made.Rows[1].Type!.Parameters[0]);
        Assert.Equal(10 * Millimetre, Of(made.Rows[1], Width));
    }

    [Theory]
    [InlineData(false, "Finish", "Brass é", Material, 205)]
    [InlineData(true, "Finish", "Brass é", Material, 205)]
    [InlineData(false, "Part", "Handle : Café", Part, 223)]
    [InlineData(true, "Part", "Handle : Café", Part, 223)]
    [InlineData(true, "Finish", "Brass", Material, 202)]
    public void AnUnverifiedElementNameCannotSelectADifferentElement(bool eightBit, string column, string name, int key, int id)
    {
        Element[] elements = [.. Elements,
            new() { Id = 205, Name = "Brass é", CategoryId = Materials },
            new() { Id = 206, Name = "Brass й", CategoryId = Materials },
            new() { Id = 223, Name = "Café", SymbolFamilyId = 220 },
            new() { Id = 224, Name = "Cafй", SymbolFamilyId = 220 }];
        // The second row forces the 8-bit fallback even when the first row's cell is ASCII.
        string text = $",{column}##OTHER##\nnew,{name}\ncafé,{name}\n";
        var (table, error) = FamilyTypeCatalog.Parse((eightBit ? Encoding.Latin1 : Encoding.UTF8).GetBytes(text));
        Assert.Null(error);
        Assert.Equal(eightBit, table!.EightBit);
        var made = FamilyTypeCatalog.Synthesize(table, Types(Saved()), Declared(), elements, null, id => (int)id, key => key);
        Assert.Null(made.Error);
        var row = made.Rows[0];
        if (eightBit && name.Contains('é'))
        {
            Assert.Null(row.Type);
            Assert.Equal("catalog-value", row.Refusal?.Code);
            Assert.Contains("code page", row.Refusal!.Detail);
        }
        else Assert.Equal(id, Of(row, key));
    }

    [Theory]
    [InlineData("Unknown##OTHER##", "no parameter is named")]
    [InlineData("Width##LENGTH##MILLIMETERS,Width##LENGTH##MILLIMETERS", "two columns")]
    [InlineData("Width##ANGLE##DEGREES", "is a ANGLE")]
    [InlineData("Width##LENGTH##CUBITS", "is not known")]
    [InlineData("Width##LENGTH##DEGREES", "is not measured in")]
    [InlineData("Width##LENGTH##SQUARE_METERS", "is not measured in")]
    [InlineData("Width##LENGTH##GENERAL", "is not measured in")]
    [InlineData("Width##LENGTH##", "has no unit")]
    [InlineData("Width##OTHER##", "is a OTHER")]
    [InlineData("Count##LENGTH##MILLIMETERS", "a whole number")]
    [InlineData("Caption##LENGTH##MILLIMETERS", "no measure")]
    [InlineData("Примерная ширина##LENGTH##MILLIMETERS", "the types store no value")]
    public void AColumnThatIsNotUnderstoodRefusesEveryRow(string columns, string why)
    {
        var made = Made($",{columns}\nnew,1,1");

        Assert.Contains(why, made.Error);
        Assert.Equal("catalog-column", Assert.Single(made.Rows).Refusal!.Code);
        Assert.Empty(made.Added);
    }

    [Theory]
    [InlineData("LENGTH", "MILLIMETERS", true)]
    [InlineData("SECTION_DIMENSION", "MILLIMETERS", true)]
    [InlineData("SECTION_PROPERTY", "CENTIMETERS", true)]
    [InlineData("SECTION_AREA", "SQUARE_CENTIMETERS", true)]
    [InlineData("SECTION_MODULUS", "CUBIC_CENTIMETERS", true)]
    [InlineData("MOMENT_OF_INERTIA", "CENTIMETERS_TO_THE_FOURTH_POWER", true)]
    [InlineData("MASS_PER_UNIT_LENGTH", "KILOGRAMS_PER_METER", true)]
    [InlineData("HVAC_COOLING_LOAD", "WATTS", true)]
    [InlineData("HVAC_AIR_FLOW", "CUBIC_METERS_PER_HOUR", true)]
    [InlineData("NUMBER", "GENERAL", true)]
    [InlineData("MASS", "KILOGRAMS_PER_METER", false)]
    [InlineData("ANGLE", "MILLIMETERS", false)]
    [InlineData("ANGLE", "GENERAL", false)]
    [InlineData("NO_SUCH_TYPE", "MILLIMETERS", false)]
    public void AUnitMeasuresTheTypesRevitMeasuresInIt(string type, string unit, bool measures) =>
        Assert.Equal(measures, FamilyTypeCatalog.Measures(type, unit));

    [Theory]
    [InlineData("0", null)]
    [InlineData("1", null)]
    [InlineData("2", "neither yes")]
    [InlineData("-1", "neither yes")]
    public void AYesOrNoIsOneOrZero(string cell, string? why)
    {
        var formulas = new FamilyFormulas(null!, new RvtIO.Parsing.WideBlockWalker.Walk(), new Dictionary<long, FamilyFormulas.Row>
        {
            [Count] = new(Count, StorageType.Integer, null, false, default) { Name = "Shown", YesNo = true },
        }, []);

        var row = Assert.Single(Made($",Shown##OTHER##\nnew,{cell}", formulas: formulas).Rows);

        Assert.Equal(why == null, row.Refusal == null);
        if (why != null) Assert.Contains(why, row.Refusal!.Detail);
    }

    [Fact]
    public void ANameThatTwoParametersHaveRefusesEveryRow()
    {
        var formulas = new FamilyFormulas(null!, new RvtIO.Parsing.WideBlockWalker.Walk(), new Dictionary<long, FamilyFormulas.Row>
        {
            [Width] = new(Width, StorageType.Double, null, false, default) { Name = "Same" },
            [Count] = new(Count, StorageType.Integer, null, false, default) { Name = "Same" },
        }, []);

        Assert.Contains("several parameters", Made(",Same##OTHER##\nnew,1", formulas: formulas).Error);
    }

    // A count is read from its digits: a decimal is refused however close it is to a whole number.
    [Theory]
    [InlineData("3", 3)]
    [InlineData("1000000001", 1000000001)]
    [InlineData("1000000001.00000001", null)]
    [InlineData("1e-324", null)]
    [InlineData("3.0", null)]
    public void ACountIsWrittenAsDigits(string cell, int? count)
    {
        var row = Assert.Single(Made($",Count##OTHER##\nnew,{cell}").Rows);

        if (count is int whole) Assert.Equal(whole, Of(row, Count));
        else
        {
            Assert.Equal("catalog-value", row.Refusal?.Code);
            Assert.Contains("not a whole number", row.Refusal!.Detail);
        }
    }

    // A converted cell is the saved number only where its printed digits do not tell it from that number.
    [Theory]
    [InlineData("304.8", true)]
    [InlineData("304.80000000000018", false)]
    [InlineData("304.80000000000027", false)]
    [InlineData("304.80000000000055", false)]
    public void AConvertedCellIsTheSavedNumberOnlyWhereItsDigitsShowIt(string cell, bool saved)
    {
        var stored = Types(new RvtFamilyType("saved", [Value(Width, StorageType.Double, 1.0), Value(Count, StorageType.Integer, 2)]));

        var row = Assert.Single(Made($",Width##LENGTH##MILLIMETERS\nnew,{cell}", stored).Rows);

        Assert.Equal(saved, ReferenceEquals(row.Type!.Parameters.Single(item => item.Id == Width), stored.Types[0].Parameters.Single(item => item.Id == Width)));
        Assert.Equal(double.Parse(cell, System.Globalization.CultureInfo.InvariantCulture) * Millimetre, (double)Of(row, Width)!, 1e-15);
    }

    // A value close to the saved one is another value: the saved geometry is not its geometry, so the type does not take it.
    [Fact]
    public void AValueNearTheSavedOneIsNotAlikeInTheStoredTypes()
    {
        var stored = Types(Saved());

        var made = Made(",Width##LENGTH##MILLIMETERS\nnear,10.000000002\nsame,10", stored);
        var extended = FamilyTypeCatalog.Extended(stored, made.Added);

        Assert.DoesNotContain((long)Width, extended.AlikeSaved[1]);
        Assert.Contains((long)Width, extended.AlikeSaved[2]);
    }

    // A description shapes nothing: a type that stores none does not stand in the way.
    [Fact]
    public void ARemarkTheTypesDoNotStoreIsNotRead()
    {
        var made = Made(",Description##OTHER##,Count##OTHER##\nnew,note,3");

        Assert.Equal(3, Of(made.Rows[0], Count));
    }

    [Theory]
    [InlineData("GENERAL", true)]
    [InlineData("MILLIMETERS", false)]
    [InlineData("CUBITS", false)]
    [InlineData("", false)]
    public void AWholeNumberColumnRequiresADimensionlessUnit(string unit, bool accepted)
    {
        var made = Made($",Count##NUMBER##{unit}\nnew,3");

        var row = Assert.Single(made.Rows);
        if (accepted) Assert.Equal(3, Of(row, Count));
        else
        {
            Assert.Equal("catalog-column", row.Refusal?.Code);
            Assert.Empty(made.Added);
        }
    }

    [Theory]
    [InlineData("Width##LENGTH##MILLIMETERS", "\"1,5\"", "is not a number")]
    [InlineData("Count##OTHER##", "1.5", "not a whole number")]
    [InlineData("Finish##OTHER##", "Gold", "does not name one element")]
    [InlineData("Finish##OTHER##", "Twin", "does not name one element")]
    [InlineData("Part##OTHER##", "Handle : Huge", "does not name one element")]
    [InlineData("Width##LENGTH##MILLIMETERS", "1,2", "cells")]
    // A finite number of metres that is no finite number of feet.
    [InlineData("Width##LENGTH##METERS", "1e308", "too large")]
    [InlineData("Width##LENGTH##METERS", "-1e308", "too large")]
    public void ACellThatIsNotUnderstoodRefusesItsRow(string column, string cell, string why)
    {
        var made = Made($",{column}\nbad,{cell}");

        var refusal = Assert.Single(made.Rows).Refusal!;
        Assert.Equal("catalog-value", refusal.Code);
        Assert.Contains(why, refusal.Detail);
        Assert.Equal([-1], made.TypeIndex);
    }

    // Without relations read, every parameter may shape the family.
    [Fact]
    public void AnEmptyCellOfAParameterTheFamilyMayReadRefusesItsRow()
    {
        var made = Made(",Width##LENGTH##MILLIMETERS,Count##OTHER##\nbad,,2");

        Assert.Contains("no value for Width", Assert.Single(made.Rows).Refusal!.Detail);
    }

    [Fact]
    public void OfRowsOfOneNameTheFirstIsTheType()
    {
        var made = Made(",Count##OTHER##\ntwice,1\ntwice,2\nsame,3\nsame,3\n,4");

        Assert.Equal([null, "catalog-value", null, null, "catalog-value"], made.Rows.Select(row => row.Refusal?.Code));
        Assert.Equal(1, Of(made.Rows[0], Count));
    }

    // A row that an earlier one of its name shadows loads nothing: its cells do not decide what the columns are.
    [Fact]
    public void AShadowedRowDoesNotDecideWhatTheColumnsAre()
    {
        var unset = Types(new RvtFamilyType("saved", [.. Saved().Parameters.Select(parameter =>
            parameter.Id == Part ? Value(Part, StorageType.ElementId, null) : parameter)]));

        var made = Made(",Part##OTHER##\nsame,Handle : Small\ncontrol,Handle : Large\nsame,Bad", unset);

        Assert.Null(made.Error);
        Assert.Equal(221, Of(made.Rows[0], Part));
        Assert.Equal(222, Of(made.Rows[1], Part));
        Assert.Equal("catalog-value", made.Rows[2].Refusal?.Code);
    }

    // What the catalogue does not list is that of the current type: not of the first one, nor of the one named as the row.
    [Theory]
    [InlineData("new")]
    [InlineData("other")]
    public void ARowStandsOnTheCurrentType(string name)
    {
        var other = new RvtFamilyType("other", [.. Saved().Parameters.Select(parameter =>
            parameter.Id == Count ? Value(Count, StorageType.Integer, 5) : parameter)]);

        var made = Made($",Caption##OTHER##\n{name},1", Types(other, Saved()) with { CurrentIndex = 1 });

        Assert.Equal(2, Of(made.Rows[0], Count));
    }

    [Theory]
    [InlineData("  a b ", "a b")]
    [InlineData("\" a\"", "a")]
    public void ATextIsStoredWithoutTheBlanksAroundIt(string cell, string stored)
    {
        var made = Made($",Caption##OTHER##\nnew,{cell}");

        Assert.Equal(stored, Of(made.Rows[0], Caption));
    }

    // In code page 866 the last byte is a letter; taken to be in 1251 it is a no-break space.
    [Fact]
    public void ABlankThatMayBeALetterOfAnotherCodePageIsNotCutOff()
    {
        byte[] bytes = [.. ",Caption##OTHER##\nnew,10"u8, 0xA0];

        var row = Assert.Single(FamilyTypeCatalog.Synthesize(FamilyTypeCatalog.Parse(bytes).Table!, Types(Saved()), Declared(), Elements, null,
            id => (int)id, key => key).Rows);

        Assert.Contains("code page", row.Refusal!.Detail);
    }

    [Fact]
    public void ARowGivesAValueToAParameterTheSavedTypeLeavesWithout()
    {
        var saved = Saved();
        saved.Parameters.Single(parameter => parameter.Id == Caption).HasNoRevitValue = true;

        var made = Made(",Caption##OTHER##\nnew,text", Types(saved));

        Assert.True(made.Rows[0].Type!.Parameters.Single(parameter => parameter.Id == Caption).HasRevitValue);
    }

    // A measured value is that of the geometry, which the file does not hold for a row.
    [Fact]
    public void AMeasuredParameterHasNoValueInARow()
    {
        var made = Made(",Count##OTHER##\nnew,3", formulas: Declared(reporting: true));

        Assert.Null(Of(made.Rows[0], Width));
    }

    [Fact]
    public void AMeasuredParameterAFormulaReadsRefusesEveryRow()
    {
        var made = Made(",Count##OTHER##\nnew,3", formulas: Declared(reporting: true, read: true));

        Assert.Equal("underdetermined", made.Rows[0].Refusal?.Code);
    }

    // The measured value shapes the row and labels a dimension: the row is given the saved one, which its computation checks.
    [Theory]
    [InlineData(10, false, null)]
    [InlineData(11, false, "underdetermined")]
    [InlineData(10, true, "underdetermined")]
    public void AMeasuredParameterOfADimensionIsGivenAsSaved(int drawn, bool alignment, string? code)
    {
        var records = SyntheticFamily.Leaf() with
        {
            Dimensions =
            [
                new(70, alignment, [1, 0, 0], 12, [0], [new(2, 0, -1), new(3, 0, -1)], [Width], [drawn * Millimetre],
                    new HashSet<int>()),
            ],
        };

        var made = Made(",Count##OTHER##\nnew,3", formulas: Declared(reporting: true, read: true), records: records);

        Assert.Equal(code, made.Rows[0].Refusal?.Code);
        if (code != null) return;
        Assert.Equal([Width], made.Measured);
        Assert.Equal(10 * Millimetre, Of(made.Rows[0], Width));
    }

    // What a formula or the geometry gives a parameter of an unknown kind in a row is not known: where the geometry reads it, the
    // row is not shaped as the saved type.
    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    public void ACalculatedParameterOfAnUnknownKindThatTheGeometryReadsRefusesTheRows(bool formula, bool reporting, bool used)
    {
        const int unknown = 110;
        var saved = Types(new RvtFamilyType("saved", [.. Saved().Parameters, Value(unknown, StorageType.None, null)]));
        var declared = Declared();
        var formulas = new FamilyFormulas(null!, new RvtIO.Parsing.WideBlockWalker.Walk(),
            new Dictionary<long, FamilyFormulas.Row>(declared.Declarations)
            {
                [unknown] = new(unknown, StorageType.None, formula ? 0 : null, reporting, default),
            }, []);
        var records = SyntheticFamily.Leaf() with { UsedParameters = used ? new HashSet<long> { unknown } : new HashSet<long>() };

        var made = Made(",Count##OTHER##\nnew,3", saved, formulas, records);

        Assert.Equal(used ? "underdetermined" : null, made.Rows[0].Refusal?.Code);
    }

    // An instance is left out of the relations where no listed type shows it: the types of the rows are listed with the stored ones.
    [Fact]
    public void ARowThatShowsAnInstanceNoStoredTypeShowsKeepsIt()
    {
        var stored = Types(new RvtFamilyType("saved", [Value(Count, StorageType.Integer, 0)]));
        var records = SyntheticFamily.Leaf() with
        {
            Instances = [new(60, 61, 61, [0, 0, 0], [[1, 0, 0], [0, 1, 0], [0, 0, 1]], -1, null, null, true)],
            Symbols = [new FamilySymbolRecord(61, 999, [], new Dictionary<int, FamilyLocalPlane>())],
            Associations = [new(60, (long)BuiltInParameter.IS_VISIBLE_PARAM, Count)],
        };
        var made = Made(",Count##OTHER##\nshown,1", stored);

        var extended = FamilyTypeCatalog.Extended(stored, made.Added);

        Assert.Equal([60], FamilyEmptyContent.NeverShown(records, stored, []));
        Assert.Empty(FamilyEmptyContent.NeverShown(records, extended, []));
        Assert.DoesNotContain((long)Count, extended.StoredAlike);
        Assert.DoesNotContain((long)Count, extended.AlikeSaved[1]);
        Assert.Contains((long)Count, stored.StoredAlike);
        Assert.Single(stored.Types);
    }

    // The catalogue of a family file is read by the reader option, and leaves the stored types as they are read without it.
    [Fact]
    public void TheReaderReadsACatalogueBesideTheStoredTypes()
    {
        using var source = new StandaloneFamilyParameterTests();
        string path = source.CreateSource();
        var plain = RvtDocument.Open(path);
        var caption = plain.FamilyTypes!.Types[plain.FamilyTypes.CurrentIndex].Parameters
            .First(parameter => parameter.StorageType == StorageType.String && parameter.Id > 0);
        var document = RvtDocument.Open(path, new RvtReaderOptions
        {
            FamilyTypeCatalog = Encoding.UTF8.GetBytes($",{caption.Definition.Name}##OTHER##\nnew,catalogued\n"),
        });

        Assert.Null(plain.FamilyCatalogTypes);
        Assert.Equal(plain.FamilyTypes.Types.Select(type => (type.Name, string.Join('|', type.Parameters.Select(item => item.Value)))),
            document.FamilyTypes!.Types.Select(type => (type.Name, string.Join('|', type.Parameters.Select(item => item.Value)))));
        var row = Assert.Single(document.FamilyCatalogTypes!);
        Assert.Equal("new", row.Name);
        Assert.Equal(document.FamilyCatalogError == null, row.Refusal == null);
        Assert.Throws<ArgumentOutOfRangeException>(() => ElementMeshes.ComputeCatalogType(document, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => ElementMeshes.BuildCatalogTypeProgram(document, [1], 1));
    }

    // A family saved without a type of its own still says that it has none: only its catalogue stands on what its parameters hold.
    [Fact]
    public void ACatalogueOfAFamilyWithoutTypesStandsOnTheValuesOfItsParameters()
    {
        using var source = new StandaloneFamilyParameterTests();
        var document = RvtDocument.Open(source.CreateSource(typeTable: (-1, null)), new RvtReaderOptions
        {
            FamilyTypeCatalog = Encoding.UTF8.GetBytes(",Proof##OTHER##\nnew,catalogued\n"),
        });

        Assert.Null(document.FamilyTypes);
        Assert.Null(document.FamilyTypesError);
        Assert.Null(document.FamilyCatalogError);
        var row = Assert.Single(document.FamilyCatalogTypes!);
        Assert.Null(row.Refusal);
        Assert.Equal("catalogued", row.Type!.Parameters.Single(parameter => parameter.Definition.Name == "Proof").Value);
    }

    [Fact]
    public void ATextThatIsNoCatalogueIsSaidSoAndTheFamilyIsReadAsWithoutIt()
    {
        using var source = new StandaloneFamilyParameterTests();
        var document = RvtDocument.Open(source.CreateSource(), new RvtReaderOptions { FamilyTypeCatalog = "a,b"u8.ToArray() });

        Assert.NotNull(document.FamilyTypes);
        Assert.Null(document.FamilyCatalogTypes);
        Assert.NotEmpty(document.FamilyCatalogError!);
    }
}
