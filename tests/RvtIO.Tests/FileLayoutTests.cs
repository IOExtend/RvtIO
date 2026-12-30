using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The relation of a file's class schema to the Revit 2022 table (<see cref="FileLayout"/>): renumbered classes found by
/// name, fields matched by declaring class and name, and the same answers as the plans of <see cref="R22Transcoder"/> for a read.</summary>
public class FileLayoutTests
{
    private static SchemaField Field(string name, byte type, byte mods = 0, int? reference = null) =>
        new(name, type, mods, 0, null, reference, null, null);

    private static SchemaDocument Shipped()
    {
        using var stream = typeof(RvtFileReader).Assembly.GetManifestResourceStream("RvtIO.Resources.r22_schemas.json")!;
        return TfSchemaReader.ReadShipped2022(stream);
    }

    private static SchemaDocument Canonical() => new()
    {
        Classes =
        [
            new(1, "Identifier", 0, 1, [Field("m_id", 4)], []),
            new(10, "Store", 0, 1, [Field("m_value", 4)], []),
            new(11, "Holder", 0, 1, [Field("m_a", 4), Field("m_b", 4), Field("m_id", 4), Field("m_gone", 4)], []),
            new(12, "Derived", 11, 1, [Field("m_d", 4)], []),
        ],
    };

    // Holder is renumbered to 5, its fields are stored in another order, m_extra does not exist in 2022, m_gone does not exist
    // in the file and m_id is 64 bits wide under the name m_id64; Derived is renumbered to 7 and Unknown has no counterpart.
    private static SchemaDocument OwnSchema() => new()
    {
        Classes =
        [
            new(1, "Identifier", 0, 2, [Field("m_id64", 11)], []),
            new(3, "Store", 0, 1, [Field("m_value", 4)], []),
            new(5, "Holder", 0, 1, [Field("m_b", 4), Field("m_extra", 4), Field("m_id64", 11), Field("m_a", 4)], []),
            new(7, "Derived", 5, 1, [Field("m_d", 4)], []),
            new(9, "Unknown", 0, 1, [Field("m_x", 4)], []),
        ],
    };

    [Fact]
    public void ClassesAreFoundByName()
    {
        var layout = new FileLayout(OwnSchema(), Canonical(), 8);
        Assert.Equal(8, layout.IdWidth);
        Assert.Equal(1, layout.Canonical(1));
        Assert.Equal(10, layout.Canonical(3));
        Assert.Equal(11, layout.Canonical(5));
        Assert.Equal(12, layout.Canonical(7));
        Assert.Equal(0, layout.Canonical(9));
        Assert.Equal(0, layout.Canonical(404));
        Assert.True(layout.Declares(9));
        Assert.False(layout.Declares(404));
        Assert.Null(layout.PlanOf(9));
    }

    [Fact]
    public void FieldsAreMatchedByDeclaringClassAndNameInTheOrderOfTheFile()
    {
        var plan = new FileLayout(OwnSchema(), Canonical(), 8).PlanOf(5)!;
        Assert.Equal(["m_b", "m_extra", "m_id64", "m_a"], plan.FileFields.Select(f => f.Field.Name));
        Assert.Equal(["m_a", "m_b", "m_id", "m_gone"], plan.CanonicalFields.Select(f => f.Field.Name));
        // m_b is the 2nd 2022 field, m_extra has none, the 64-bit m_id64 stands for m_id, m_a is the 1st
        Assert.Equal([1, -1, 2, 0], plan.CanonicalIndex);
        Assert.Equal([false, false, true, false], plan.Narrowed);
        // m_gone is absent from the file: absent, not defaulted
        Assert.Equal([true, true, true, false], plan.CanonicalPresent);
        Assert.True(plan.Reordered);
    }

    [Fact]
    public void ABaseClassFieldKeepsItsDeclaringClassInTheChain()
    {
        var plan = new FileLayout(OwnSchema(), Canonical(), 8).PlanOf(7)!;
        Assert.Equal(["Holder.m_b", "Holder.m_extra", "Holder.m_id64", "Holder.m_a", "Derived.m_d"],
            plan.FileFields.Select(f => f.Declaring.Name + "." + f.Field.Name));
        Assert.Equal([1, -1, 2, 0, 4], plan.CanonicalIndex);
    }

    [Fact]
    public void TheRevit2022TableIsItsOwnLayout()
    {
        var table = Shipped();
        var layout = new FileLayout(table, table, 4);
        foreach (var c in table.Classes.GroupBy(c => c.Id).Select(g => g.First()))
        {
            // a name that two classes share keeps the lowest id: the class is then its namesake's number
            int canonical = layout.Canonical(c.Id);
            Assert.True(canonical == c.Id || table.Classes.Any(o => o.Name == c.Name && o.Id < c.Id), c.Name);
            if (canonical != c.Id || layout.PlanOf(c.Id) is not { } plan) continue;
            Assert.False(plan.Reordered, c.Name);
            Assert.Equal(Enumerable.Range(0, plan.FileFields.Length).ToArray(), plan.CanonicalIndex);
            Assert.All(plan.CanonicalPresent, present => Assert.True(present));
        }
    }

    [SkippableTheory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(10)]
    [InlineData(20)]
    [InlineData(40)]
    [InlineData(80)]
    public void ThePlansOfAFileMatchItsFieldsToTheCanonicalOnesByName(int position)
    {
        string path = TestFiles.Nth(position);
        var file = TfSchemaReader.Load(path);
        var canonical = Shipped();
        int width = file.Classes.Any(c => c.Name == "Identifier" && c.Fields.Any(f => f.Stored && f.Name == "m_id64" && f.Type == 11)) ? 8 : 4;
        var layout = new FileLayout(file, canonical, width);
        int compared = 0;
        foreach (var c in file.Classes.GroupBy(c => c.Id).Select(g => g.First()))
        {
            // a class is the canonical class of its name (the lowest number when two share it), or none
            int expectedClass = canonical.Classes.Where(o => o.Name == c.Name).Select(o => o.Id).DefaultIfEmpty(0).Min();
            Assert.Equal(expectedClass, layout.Canonical(c.Id));
            var plan = layout.PlanOf(c.Id);
            if (expectedClass == 0 || plan is null) continue;
            Assert.Equal(plan.FileFields.Length, plan.CanonicalIndex.Length);
            Assert.Equal(plan.CanonicalFields.Length, plan.CanonicalPresent.Length);
            var matched = new HashSet<int>();
            for (int k = 0; k < plan.FileFields.Length; k++)
            {
                int index = plan.CanonicalIndex[k];
                if (index < 0) continue;
                Assert.True(matched.Add(index), c.Name + ": a canonical field is taken twice");
                var (fileDeclaring, fileField) = plan.FileFields[k];
                var (canonicalDeclaring, canonicalField) = plan.CanonicalFields[index];
                Assert.Equal(fileDeclaring.Name, canonicalDeclaring.Name);
                // a widened field keeps the name of the 32-bit one without the "64"
                Assert.True(fileField.Name == canonicalField.Name
                    || plan.Narrowed[k] && fileField.Name == canonicalField.Name + "64", $"{c.Name}.{fileField.Name}");
            }
            for (int j = 0; j < plan.CanonicalPresent.Length; j++) Assert.Equal(matched.Contains(j), plan.CanonicalPresent[j]);
            compared++;
        }
        Assert.True(compared > 100, $"{compared} classes compared");
    }}
