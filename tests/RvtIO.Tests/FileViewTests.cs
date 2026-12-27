using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The decoders read a file by its own class numbers and field order while a file view is in scope.</summary>
public class FileViewTests
{
    private static SchemaDocument Shipped()
    {
        using var stream = typeof(RvtFileReader).Assembly.GetManifestResourceStream("RvtIO.Resources.r22_schemas.json")!;
        return TfSchemaReader.ReadShipped2022(stream);
    }

    // A file whose classes carry other numbers (shifted by a constant) and whose Element fields are stored in reverse order.
    private static SchemaDocument Renumbered(SchemaDocument shipped, int shift, int reversedClass)
    {
        var classes = shipped.Classes.Select(c => c with
        {
            Id = c.Id + shift,
            Base = c.Base == 0 ? 0 : c.Base + shift,
            Fields = c.Id == reversedClass ? [.. Enumerable.Reverse(c.Fields)] : c.Fields,
        }).ToList();
        return new SchemaDocument { Classes = classes };
    }

    [Fact]
    public void ARenumberedFileKeepsTheCanonicalNumbersAndTheOrderOfTheFile()
    {
        var shipped = Shipped();
        int element = shipped.Classes.First(c => c.Name == "Element" && c.Fields.Count > 1).Id;
        var file = Renumbered(shipped, 5000, element);
        var layout = new FileLayout(file, shipped, 4);

        var plain = TfBlockDeserializer.SerializationFields(element)!;
        using (TfBlockDeserializer.UseFile(layout, null))
        {
            var own = TfBlockDeserializer.SerializationFields(element)!;
            Assert.Equal(plain.Count, own.Count);
            // the fields of the declared class are stored the other way round, each still the field of its canonical class
            var declared = plain.Where(f => f.Declaring == element).ToList();
            var ownDeclared = own.Where(f => f.Declaring == element).ToList();
            Assert.Equal(declared.AsEnumerable().Reverse(), ownDeclared);
            Assert.Equal((ushort)element, TfBlockDeserializer.CanonicalTag((ushort)(element + 5000)));
        }
        // outside the scope the decoders are those of Revit 2022 again
        Assert.Equal(plain, TfBlockDeserializer.SerializationFields(element));
        Assert.Equal((ushort)element, TfBlockDeserializer.CanonicalTag((ushort)element));
    }

    [Fact]
    public void AClassOfTheFileThatRevit2022DoesNotHaveIsNotACanonicalClass()
    {
        var shipped = Shipped();
        var file = Renumbered(shipped, 0, -1);
        file.Classes.Add(new(30000, "ClassOnlyTheFileHas", 0, 1, [], []));
        var layout = new FileLayout(file, shipped, 4);
        using (TfBlockDeserializer.UseFile(layout, null))
        {
            // it gets a number of its own beyond every 2022 class, and a tag the file does not declare gets none
            Assert.Equal((ushort)(0x4000 + 30000), TfBlockDeserializer.CanonicalTag(30000));
            Assert.Equal(ushort.MaxValue, TfBlockDeserializer.CanonicalTag(31000));
        }
    }
}
