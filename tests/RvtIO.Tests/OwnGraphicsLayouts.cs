using RvtIO.Parsing;

namespace RvtIO.Tests;

/// <summary>File layouts and block writers for the graphics tests of files read by their own class schema: the classes of Revit 2022
/// with other class numbers, a GInfo that stores the category first and wider, and fields only the file has.</summary>
internal static class OwnGraphicsLayouts
{
    internal static SchemaDocument Shipped()
    {
        using var stream = typeof(RvtFileReader).Assembly.GetManifestResourceStream("RvtIO.Resources.r22_schemas.json")!;
        return TfSchemaReader.ReadShipped2022(stream);
    }

    internal static SchemaField StoredField(string name, byte type, byte mods = 0, int? reference = null) =>
        new(name, type, mods, 0, null, reference, null, null);

    /// <summary>The layout of a file whose classes are those of Revit 2022 numbered <paramref name="shift"/> higher; each edit gets the
    /// stored fields of the class (by its 2022 number) and returns the fields the file stores.</summary>
    internal static FileLayout Layout(int idWidth, int shift = 0, params (int Class, Func<List<SchemaField>, List<SchemaField>> Edit)[] edits)
    {
        var shipped = Shipped();
        int Moved(int id) => id > 0 ? id + shift : id;
        var classes = shipped.Classes.Select(c =>
        {
            var fields = c.Fields;
            foreach (var (target, edit) in edits)
                if (target == c.Id) fields = edit([.. fields]);
            return c with
            {
                Id = c.Id + shift, Base = Moved(c.Base),
                Fields = [.. fields.Select(f => f with { Ref = f.Ref is int r ? Moved(r) : null, Ref2 = f.Ref2 is int r2 ? Moved(r2) : null })],
            };
        }).ToList();
        return new FileLayout(new SchemaDocument { Classes = classes }, shipped, idWidth);
    }

    /// <summary>The GInfo (class 1247) of a later release: the category identifier comes first.</summary>
    internal static (int Class, Func<List<SchemaField>, List<SchemaField>> Edit) CategoryFirst =>
        (1247, fields => [.. fields.Where(f => f.Name == "m_categoryId"), .. fields.Where(f => f.Name != "m_categoryId")]);

    /// <summary>Appends a field of the file to a class, or puts it in front of the named field of that class.</summary>
    internal static (int Class, Func<List<SchemaField>, List<SchemaField>> Edit) Adds(int cls, SchemaField added, string? before = null) =>
        (cls, fields =>
        {
            int at = before == null ? fields.Count : fields.FindIndex(f => f.Name == before);
            fields.Insert(at, added);
            return fields;
        });

    /// <summary>Replaces a field of a class with another one the file stores in its place.</summary>
    internal static (int Class, Func<List<SchemaField>, List<SchemaField>> Edit) Replaces(int cls, string name, SchemaField with) =>
        (cls, fields =>
        {
            fields[fields.FindIndex(f => f.Name == name)] = with;
            return fields;
        });

    /// <summary>Removes a field of a class: the file does not store it.</summary>
    internal static (int Class, Func<List<SchemaField>, List<SchemaField>> Edit) Drops(int cls, string name) =>
        (cls, fields =>
        {
            fields.RemoveAll(f => f.Name == name);
            return fields;
        });

    /// <summary>Writes what a block of a file stores in the width of the file's identifiers.</summary>
    internal sealed class Wire(BinaryWriter writer, int idWidth, bool categoryFirst, int shift = 0)
    {
        internal BinaryWriter W => writer;

        internal void Id(long value)
        {
            if (idWidth == 8) writer.Write(value);
            else writer.Write(checked((int)value));
        }

        /// <summary>A GInfo: tag, control command, category and flags in the order and width of the file.</summary>
        internal void Info(int tag, int control, long category, uint flags)
        {
            if (categoryFirst) Id(category);
            writer.Write(tag);
            writer.Write(control);
            if (!categoryFirst) Id(category);
            writer.Write(flags);
        }

        internal int InfoSize => 12 + idWidth;

        /// <summary>A pointer to an object of a class: the handle and the class tag the file stores for it.</summary>
        internal void Pointer(uint handle, ushort cls)
        {
            writer.Write(handle);
            writer.Write((ushort)(cls + shift));
        }

        internal void Doubles(int count, double value = 0)
        {
            for (int i = 0; i < count; i++) writer.Write(value);
        }
    }

    /// <summary>The block frame of a GElement: owner, opaque word, size, class tag; the size and its copy are set by <see cref="Close"/>.</summary>
    internal static void Open(BinaryWriter writer, int owner, int shift = 0)
    {
        writer.Write(owner);
        writer.Write(0xdecafbadU);
        writer.Write(0u);
        writer.Write((ushort)(2007 + shift));
    }

    internal static byte[] Close(MemoryStream stream, BinaryWriter writer)
    {
        writer.Write(0u);
        var bytes = stream.ToArray();
        uint size = (uint)bytes.Length - 16;
        BitConverter.GetBytes(size).CopyTo(bytes, 8);
        BitConverter.GetBytes(size).CopyTo(bytes, bytes.Length - 4);
        return bytes;
    }
}
