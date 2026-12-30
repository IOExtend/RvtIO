using System.Reflection;
using System.Text;
using RvtIO.Parsing;

namespace RvtIO.Tests;

/// <summary>What the tests of the readers that follow the class schema of the file itself share: a file schema made from the
/// shipped Revit 2022 table with the fields of single classes changed, and a way to run the private single-record readers on bytes.</summary>
internal static class OwnLayoutTestSupport
{
    private const BindingFlags NonPublicStatic = BindingFlags.NonPublic | BindingFlags.Static;

    internal static SchemaDocument Shipped()
    {
        using var stream = typeof(RvtFileReader).Assembly.GetManifestResourceStream("RvtIO.Resources.r22_schemas.json")!;
        return TfSchemaReader.ReadShipped2022(stream);
    }

    /// <summary>A stored field of a file schema.</summary>
    internal static SchemaField Field(string name, byte type, byte mods = 0, int? reference = null, int? fixedCount = null) =>
        new(name, type, mods, 0, fixedCount, reference, null, null);

    /// <summary>The shipped table, with the stored fields of one class replaced by <paramref name="change"/>'s result.</summary>
    internal static SchemaDocument WithFields(SchemaDocument shipped, int classId,
        Func<List<SchemaField>, IEnumerable<SchemaField>> change) =>
        new() { Classes = [.. shipped.Classes.Select(c => c.Id == classId ? c with { Fields = [.. change(c.Fields)] } : c)] };

    /// <summary>The class tags of the shipped table, each shifted by <paramref name="shift"/> (the file numbers its classes differently).</summary>
    internal static SchemaDocument Renumbered(SchemaDocument shipped, int shift)
    {
        static int? Moved(int? reference, int shift) => reference is int r && r > 0 ? r + shift : reference;
        return new()
        {
            Classes = [.. shipped.Classes.Select(c => c with
            {
                Id = c.Id + shift,
                Base = c.Base == 0 ? 0 : c.Base + shift,
                Fields = [.. c.Fields.Select(f => f with { Ref = Moved(f.Ref, shift), Ref2 = Moved(f.Ref2, shift) })],
            })],
        };
    }

    /// <summary>The fields of a shipped class put in the order of <paramref name="names"/>; a name the class does not have is an
    /// extra one-byte field the file alone stores.</summary>
    internal static IEnumerable<SchemaField> InOrder(List<SchemaField> fields, params string[] names) =>
        names.Select(name => fields.FirstOrDefault(f => f.Name == name) ?? Field(name, 1));

    internal static IDisposable UseFile(SchemaDocument own, int idWidth, SchemaDocument? shipped = null, ElementIdMap? ids = null) =>
        TfBlockDeserializer.UseFile(new FileLayout(own, shipped ?? Shipped(), idWidth), ids);

    /// <summary>A cursor of the deserializer over <paramref name="data"/> from <paramref name="pos"/> up to <paramref name="end"/>.</summary>
    internal static object Cursor(byte[] data, int pos = 0, int? end = null)
    {
        var type = typeof(TfBlockDeserializer).GetNestedType("Cursor", BindingFlags.NonPublic)!;
        var cursor = Activator.CreateInstance(type, nonPublic: true)!;
        type.GetField("D")!.SetValue(cursor, data);
        type.GetField("Pos")!.SetValue(cursor, pos);
        type.GetField("End")!.SetValue(cursor, end ?? data.Length);
        return cursor;
    }

    internal static int PositionOf(object cursor) => (int)cursor.GetType().GetField("Pos")!.GetValue(cursor)!;

    /// <summary>Calls a private static reader of the deserializer; the exception the reader threw comes out as it is.</summary>
    internal static object? Call(string method, params object?[] arguments)
    {
        var target = typeof(TfBlockDeserializer).GetMethods(NonPublicStatic)
            .Single(m => m.Name == method && m.GetParameters().Length == arguments.Length);
        try
        {
            return target.Invoke(null, arguments);
        }
        catch (TargetInvocationException failure) when (failure.InnerException != null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure.InnerException).Throw();
            throw;
        }
    }

    internal static byte[] Bytes(params byte[][] parts) => [.. parts.SelectMany(part => part)];

    internal static byte[] U32(uint value) => BitConverter.GetBytes(value);

    internal static byte[] I32(int value) => BitConverter.GetBytes(value);

    internal static byte[] F64(double value) => BitConverter.GetBytes(value);

    /// <summary>Starts the block of an element root: the header is written by <see cref="EndElementBlock"/>, the fields of Element follow
    /// from byte 14: eight null pointers, the document access, the element's own identifier, the level, the family, five more
    /// identifiers that are unset, and three flags. The fields of the class come after them.</summary>
    internal static BinaryWriter BeginElementBlock(MemoryStream buffer, int width, long owner, long family = -1)
    {
        var writer = new BinaryWriter(buffer);
        buffer.Position = 14;
        for (int i = 0; i < 8; i++) writer.Write(0);
        writer.Write(1);
        writer.Write(Id(width, owner));
        writer.Write(Id(width, -1));
        writer.Write(Id(width, family));
        for (int i = 0; i < 5; i++) writer.Write(Id(width, -1));
        writer.Write(new byte[3]);
        return writer;
    }

    /// <summary>Closes a block begun by <see cref="BeginElementBlock"/>: the trailing size, then the header with the narrow owner
    /// (the low half of the identifier) and the class tag.</summary>
    internal static byte[] EndElementBlock(MemoryStream buffer, BinaryWriter writer, int owner, ushort classTag)
    {
        uint size = (uint)buffer.Position - 12;
        writer.Write(size);
        buffer.Position = 0;
        writer.Write(owner);
        writer.Write(0);
        writer.Write(size);
        writer.Write(classTag);
        return buffer.ToArray();
    }

    /// <summary>An element identifier as a file of that identifier width stores it.</summary>
    internal static byte[] Id(int width, long value) => width == 8 ? BitConverter.GetBytes(value) : BitConverter.GetBytes((int)value);

    /// <summary>A counted UTF-16 string.</summary>
    internal static byte[] Text(string value) => Bytes(U32((uint)value.Length), Encoding.Unicode.GetBytes(value));
}
