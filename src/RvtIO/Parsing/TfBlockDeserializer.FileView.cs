using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using RvtIO.Internal;

namespace RvtIO.Parsing;

internal static partial class TfBlockDeserializer
{
    // Set once a file has asked for a view; until then the ambient view is not read.
    private static int s_viewsUsed;
    private static readonly AsyncLocal<FileView?> s_view = new();
    private static readonly ConditionalWeakTable<FileLayout, FileView> s_views = new();

    /// <summary>Makes the decoders read the blocks of one file by the file's own class schema until the scope is disposed:
    /// class tags are the file's, the fields of a class are those of the file in its order, and element identifiers have the width
    /// of the file. Every key a decoder produces stays the one of the Revit 2022 class the file's class is called after.</summary>
    internal static IDisposable UseFile(FileLayout layout, ElementIdMap? ids, IReadOnlyDictionary<uint, uint>? elements = null)
    {
        var view = s_views.GetValue(layout, l => new FileView(l, ids, elements));
        Volatile.Write(ref s_viewsUsed, 1);
        var outer = s_view.Value;
        s_view.Value = view;
        return new Scope(outer);
    }

    private sealed class Scope(FileView? outer) : IDisposable
    {
        public void Dispose() => s_view.Value = outer;
    }

    /// <summary>A way back into the view in force now, for a decode that runs after the scope of the file has ended (a lazily decoded
    /// part of a block): calling it makes the same view current until the returned scope is disposed. Without a view it does nothing.</summary>
    internal static Func<IDisposable> CaptureView()
    {
        var view = s_view.Value;
        if (view == null) return static () => NoScope.Instance;
        return () =>
        {
            var outer = s_view.Value;
            s_view.Value = view;
            return new Scope(outer);
        };
    }

    private sealed class NoScope : IDisposable
    {
        internal static readonly NoScope Instance = new();
        public void Dispose() { }
    }

    /// <summary>True when the file being read stores the class (numbered as Revit 2022 numbers it) without the field: a decoder
    /// that reads the class by its 2022 layout then has to supply the field's default. False without a layout of the file.</summary>
    internal static bool FieldAbsentFromFile(int classId, string field) =>
        Volatile.Read(ref s_viewsUsed) != 0 && s_view.Value is not null
        && SerializationFields(classId) is { } fields && !fields.Any(f => f.Name == field);

    // The class number of Revit 2022 of a class tag read from a block of the file; the tag itself for a block of a 2022 file;
    // a number no class has for a class the 2022 table does not know (the reader then fails the block, as for an unknown tag).
    internal static ushort CanonicalTag(ushort tag)
    {
        if (tag == 0 || tag == 4 || Volatile.Read(ref s_viewsUsed) == 0 || s_view.Value is not { } view) return tag;
        return view.Canonical(tag);
    }

    private static long ReadWideInteger(Cursor c)
    {
        if (c.Pos + 8 > c.End) throw Fail;
        long value = LittleEndianBytes.I64(c.D, c.Pos);
        c.Pos += 8;
        return value;
    }

    /// <summary>Leaves a widened scalar unknown when it cannot fit the legacy 32-bit slot.</summary>
    internal static int? NarrowScalar(long value, bool unsigned = false) =>
        value >= int.MinValue && value <= (unsigned ? uint.MaxValue : (long)int.MaxValue)
            ? unchecked((int)value) : null;

    internal static int? NarrowFieldScalar(TfField field, long value)
    {
        int? scalar = NarrowScalar(value, unsigned: field.Type == 5);
        if (scalar == null && DiagnosticSink.IsActive)
            DiagnosticSink.WriteLine($"Dropped widened field {field.QualifiedKey}: value {value} does not fit its 32-bit type.");
        return scalar;
    }

    // In history entries, only resolve identifiers the file can already represent without allocating a key.
    internal static bool TryGetFileIdKey(long value, out int key)
    {
        if (s_view.Value?.Ids is { } ids) return ids.TryGetKey(value, out key);
        key = unchecked((int)value);
        return key == value;
    }

    private static int NarrowId(long value)
    {
        if (s_view.Value?.Ids is { } ids) return ids.Key(value);
        // Without a key map of the file the 2022 read took the low 32 bits of a wide identifier, as the rewrite did.
        return unchecked((int)value);
    }

    /// <summary>The byte width of an element identifier in the file being read: 8 for a file of 64-bit identifiers read by its own layout, else 4.</summary>
    internal static int FileIdBytes => IdBytes;

    /// <summary>The document-local key of a 64-bit identifier of the file being read (the low 32 bits without a key map).</summary>
    internal static int FileIdKey(long value) => NarrowId(value);

    /// <summary>The original identifier of a document-local key in the current file.</summary>
    internal static long FileSourceId(int key) => s_view.Value?.Ids?.SourceId(key) ?? key;

    // A reference missing from the element table can get its key during the decode, so these reads must not race.
    internal static bool RequiresOrderedIdReads => s_view.Value is { IdWidth: 8, Ids: not null };

    internal static void DecodeInOrderWhenMappingIds(int count, Action<int> decode)
    {
        if (RequiresOrderedIdReads)
            for (int i = 0; i < count; i++) decode(i);
        else Parallel.For(0, count, decode);
    }

    /// <summary>The byte length of an entry of an element header's m_regenHistory in the file being read; null without a layout of the file
    /// or when its schema has no such shape.</summary>
    internal static int? FileRegenEntryLength() => FileRegenEntry()?.Length;

    /// <summary>The parts of an entry of an element header's m_regenHistory in the file being read, for a file of 64-bit identifiers
    /// (whose entries are not the 14 bytes of Revit 2022); null otherwise.</summary>
    internal static FileLayout.RegenEntryShape? FileRegenEntry() =>
        Volatile.Read(ref s_viewsUsed) != 0 && s_view.Value is { IdWidth: 8 } view ? view.RegenEntry() : null;

    private static int IdBytes => Volatile.Read(ref s_viewsUsed) != 0 && s_view.Value is { IdWidth: 8 } ? 8 : 4;

    /// <summary>The byte size of a class as the file being read stores it and the offset of one of its fields, for a class whose every
    /// field has a fixed width (a pointer, container or string field has none); null then, and without a layout of the file. A
    /// decoder that reads such a class by fixed offsets takes them from here for a file of another release. Null also when the file
    /// gives the field fewer than the <paramref name="width"/> bytes the decoder reads there.</summary>
    internal static (int Size, int Offset)? FixedShapeInFile(int classId, string field, int width = 0)
    {
        if (Volatile.Read(ref s_viewsUsed) == 0 || s_view.Value is null || SerializationFields(classId) is not { } fields) return null;
        int offset = -1, total = 0;
        foreach (var f in fields)
        {
            if (FixedFieldSize(f, 0) is not int size) return null;
            if (f.Name == field || f.Name == "~" + field)
            {
                if (size < width) return null;
                offset = total;
            }
            if (!AddFixedSize(ref total, size)) return null;
        }
        return offset < 0 ? null : (total, offset);
    }

    /// <summary>A field of ElementParents: a counted list of entries of <see cref="Size"/> bytes, which are references where
    /// <see cref="Ids"/> is set, or a value of that size.</summary>
    internal readonly record struct ParentPart(int Size, bool List, bool Ids);

    /// <summary>The fields of ElementParents (class 1352) in the order the file stores them: the releases differ in the number of lists.
    /// The fields of Revit 2022 where the file gives none that can be sized; null without a layout of the file.</summary>
    internal static ParentPart[]? FileParentParts() => !FileViewActive ? null : OfTable("ParentParts", static () =>
    {
        ParentPart ids = new(IdBytes, true, true);
        var parts = new List<ParentPart>();
        foreach (var f in SerializationFields(1352) ?? [])
        {
            bool list = f.Mods == 0x50;
            int? reference = f.FileRef ?? f.Ref;
            // A class reference (671) is the two-byte tag of the class.
            int? size = !list ? FixedFieldSize(f, 0)
                : f.Type == 14 && reference == 671 ? 2 : FixedFieldSize(f with { Mods = 0 }, 0);
            if (size is not int bytes) { parts.Clear(); break; }
            parts.Add(new(bytes, list, list && f.Type == 14 && reference == 20));
        }
        return parts.Any(part => part.Ids) ? parts.ToArray() : [ids, ids, new(2, true, false), ids, ids, ids, ids, ids, new(1, false, false)];
    });

    /// <summary>The largest fixed size a class or a field may have. The schema of the file declares the counts, and nested they
    /// multiply beyond any integer: a size above this is refused, so that a sum of a position and a size cannot overflow.</summary>
    internal const int MaxFixedSize = 1 << 24;

    // Both numbers are at most MaxFixedSize, so the sum cannot overflow before it is checked.
    private static bool AddFixedSize(ref int total, int size) => (total += size) <= MaxFixedSize;

    /// <summary>The bytes the file being read stores a field in, or null for a field of no fixed width.</summary>
    internal static int? FixedFieldSize(TfField f, int depth)
    {
        if (depth > 8) return null;
        int count = 1;
        if ((f.Mods >> 4) == 1) count = f.Cnt ?? 1;
        else if ((f.Mods >> 4) != 0) return null;
        // A pointer field of the low kind 3 is four bytes; the other kinds are followed by a tag and have no fixed width.
        if (f.Type == 14 && (f.Mods & 0x0F) == 3) return FixedSize(4, count);
        if ((f.Mods & 0x0F) != 0) return null;
        int? one = f.Type switch
        {
            1 or 2 => 1,
            13 => f.Ref is 524 or 1248 ? 16 : 24,
            4 or 5 => f.Wide ? 8 : 4,
            6 => 4,
            7 or 0x0B => 8,
            9 => 16,
            14 => (f.FileRef ?? f.Ref) switch
            {
                20 => IdBytes,
                int r when r > 0 => FixedClassSize(r, depth + 1),
                _ => null,
            },
            _ => null,
        };
        return one is int bytes ? FixedSize(bytes, count) : null;
    }

    internal static int? FixedSize(int one, int count) =>
        (long)one * count is >= 0 and <= MaxFixedSize and var size ? (int)size : null;

    // Kept per class and depth: classes that name each other many times would otherwise be sized once per path through them.
    private static int? FixedClassSize(int classId, int depth)
    {
        var sizes = Table.FixedSizes;
        if (sizes.TryGetValue((classId, depth), out var known)) return known;
        int? result = null;
        if (SerializationFields(classId) is { } fields)
        {
            int total = 0;
            result = 0;
            foreach (var f in fields)
            {
                if (FixedFieldSize(f, depth) is not int size || !AddFixedSize(ref total, size)) { result = null; break; }
                result = total;
            }
        }
        sizes[(classId, depth)] = result;
        return result;
    }

    /// <summary>The number of bytes an element identifier takes in the file being read: four without a layout of the file.</summary>
    internal static int IdWidthOfFile => IdBytes;

    /// <summary>The element identifier stored at <paramref name="pos"/>, as the decoders number it (a key of the identifier map for
    /// an eight-byte identifier). The caller has checked that the bytes are there.</summary>
    internal static int ReadIdAt(byte[] data, int pos) =>
        IdBytes == 8 ? NarrowId(LittleEndianBytes.I64(data, pos)) : LittleEndianBytes.I32(data, pos);

    /// <summary><see cref="ReadIdAt"/> for bytes that may be no identifier at all: a 64-bit value without a key gets none, it is not an
    /// identifier of the file.</summary>
    internal static bool TryPeekIdAt(byte[] data, int pos, out int key)
    {
        if (IdBytes == 8 && s_view.Value?.Ids is { } ids) return ids.TryGetKey(LittleEndianBytes.I64(data, pos), out key);
        key = ReadIdAt(data, pos);
        return true;
    }

    /// <summary>The key of the element identifier stored at <paramref name="pos"/>; false for bytes that are none: element ids stay below
    /// about 100 million, and a larger value is a misread unless the file already names an element so.</summary>
    internal static bool TryReadElementKeyAt(byte[] data, int pos, out int key) =>
        TryPeekIdAt(data, pos, out key) && IsElementKey(key);

    /// <summary>Whether a decoded identifier can name an element: a plausible id, or a larger one the file names (the local key of an
    /// identifier above 32 bits is always large).</summary>
    internal static bool IsElementKey(int key, int plausible = 100_000_000) => key > 0 && (key <= plausible || IsNamedKey(key));

    /// <summary>Whether the file names an element by the key, or the key was given to an identifier of it.</summary>
    internal static bool IsNamedKey(int key) => FileViewActive && s_view.Value is { } view
        && (view.Elements?.ContainsKey(unchecked((uint)key)) == true || view.Ids?.Names(key) == true);

    /// <summary>Whether the code runs under a file view (a file read by its own layout).</summary>
    internal static bool FileViewActive => Volatile.Read(ref s_viewsUsed) != 0 && s_view.Value != null;

    /// <summary>The class tag a signature scan looks for: the one a file stores for a class of Revit 2022 (the tag itself without a layout of the
    /// file), and a value no class has where the file has no such class, so that the scan finds nothing and not the zero bytes of padding.</summary>
    internal static ushort SignatureTag(int canonicalClass) => FileTagOf(canonicalClass) is { } tag and not 0 ? tag : (ushort)0xFFFD;

    /// <summary>True when <paramref name="magic"/> is the class tag an element record starts with after its size: that of the
    /// ElementHeader, 0x053C in the Revit 2022 layout, 0x04F8 in a Revit 2020 file, and the file's own number for a file read by its layout.</summary>
    internal static bool IsRecordMagic(ushort magic) =>
        magic is 0x053C or 0x04F8 || magic != 0 && magic == FileTagOf(1340);

    /// <summary>The class tag a file stores for a class of Revit 2022 (the tag itself without a layout of the file); zero when the
    /// file has no such class, a tag no block carries.</summary>
    internal static ushort FileTagOf(int canonicalClass)
    {
        if (Volatile.Read(ref s_viewsUsed) == 0 || s_view.Value is not { } view) return (ushort)canonicalClass;
        return (ushort)view.FileTagOf(canonicalClass);
    }

    /// <summary>Where the four fields of a GInfo (class 1247) lie in the file being read, as byte offsets from its start, and its size.
    /// The 2022 layout is tag, control command, category, flags; a later release stores the category first and wider.</summary>
    internal readonly record struct GInfoShape(int Size, int Tag, int Control, int Category, int Flags);

    private static readonly GInfoShape s_gInfo2022 = new(16, 0, 4, 8, 12);

    internal static GInfoShape GInfoLayout
    {
        get
        {
            if (Volatile.Read(ref s_viewsUsed) == 0 || s_view.Value is not { } view) return s_gInfo2022;
            return (view.GInfo ??= new(ReadGInfoShape())).Value;
        }
    }

    private static GInfoShape ReadGInfoShape()
    {
        if (SerializationFields(1247) is not { } fields) return s_gInfo2022;
        int tag = -1, control = -1, category = -1, flags = -1, total = 0;
        foreach (var f in fields)
        {
            // A GInfo of a release this reader has no layout for is read as 2022 stores it, and so is one whose field is shorter than
            // the readers take it to be.
            if (FixedFieldSize(f, 0) is not int size) return s_gInfo2022;
            int width = 4;
            switch (f.Name)
            {
                case "m_tag": tag = total; break;
                case "m_controlCommand": control = total; break;
                case "m_categoryId": category = total; width = IdBytes; break;
                case "m_flags": flags = total; break;
                default: width = 0; break;
            }
            if (size < width || !AddFixedSize(ref total, size)) return s_gInfo2022;
        }
        return tag < 0 || control < 0 || category < 0 || flags < 0 ? s_gInfo2022 : new GInfoShape(total, tag, control, category, flags);
    }

    // A bare ElementId: four bytes in the 2022 layout, the width of the file's identifier otherwise.
    private static int ReadElementId(Cursor c)
    {
        if (Volatile.Read(ref s_viewsUsed) != 0 && s_view.Value is { IdWidth: 8 }) return NarrowId(ReadWideInteger(c));
        return ReadI32(c);
    }

    /// <summary>A file's class schema as the decoders see it: the table of Revit 2022 with the fields of every class in the
    /// order of the file.</summary>
    internal sealed class FileView
    {
        private readonly FileLayout _layout;
        private readonly Dictionary<int, int> _fileClassOf = new();
        private readonly ConcurrentDictionary<int, ushort> _canonical = new();
        internal ElementIdMap? Ids { get; }
        /// <summary>The element table by local key. A file has a key map only when an identifier of it is above 32 bits.</summary>
        internal IReadOnlyDictionary<uint, uint>? Elements { get; }
        // A reference: threads that decode blocks of one file at once must not see a half-written shape.
        internal System.Runtime.CompilerServices.StrongBox<GInfoShape>? GInfo { get; set; }
        internal int IdWidth => _layout.IdWidth;
        internal ClassTable Table { get; }

        internal FileView(FileLayout layout, ElementIdMap? ids, IReadOnlyDictionary<uint, uint>? elements)
        {
            _layout = layout;
            _regenEntry = new(() => layout.RegenEntry());
            Ids = ids;
            Elements = elements;
            Table = new ClassTable(ShippedTable, this);
        }

        /// <summary>The 2022 number of a class tag of the file; <see cref="ushort.MaxValue"/> when 2022 has no such class.</summary>
        internal ushort Canonical(ushort tag) => _canonical.GetOrAdd(tag, t =>
            _layout.Canonical(t) is int canonical and > 0 ? (ushort)canonical
                : _layout.Declares(t) ? (ushort)(OnlyInFile + t) : ushort.MaxValue);

        internal int FileTagOf(int canonicalClass) => _layout.FileClassOf(canonicalClass);

        private readonly Lazy<FileLayout.RegenEntryShape?> _regenEntry;
        internal FileLayout.RegenEntryShape? RegenEntry() => _regenEntry.Value;

        /// <summary>The numbers from here on stand for classes only the file has: this number plus the file's number of the class.</summary>
        internal const int OnlyInFile = 0x4000;

        // A class number of a field's reference: the 2022 class of the name, or the number of a class only the file has.
        private int Reference(int fileClass) =>
            _layout.Canonical(fileClass) is int canonical and > 0 ? canonical : OnlyInFile + fileClass;

        /// <summary>A class only the file has, for the decoders that ask whether a class exists.</summary>
        internal TfClass? FileOnlyClass(int classId)
        {
            if (classId < OnlyInFile || _layout.FileClass(classId - OnlyInFile) is not { } c) return null;
            return new TfClass(c.Name, c.Base == 0 ? null : Reference(c.Base), []);
        }

        /// <summary>The fields of a 2022 class in the order the file stores them, each as the field of the 2022 class where the
        /// file has one of that declaring class and name, otherwise as a field of the file that is read and dropped.</summary>
        internal List<TfField>? Chain(int canonicalClass)
        {
            if (canonicalClass >= OnlyInFile)
            {
                // a class only the file has: every field is the file's own
                if (_layout.OwnFields(canonicalClass - OnlyInFile) is not { } own) return null;
                var all = new List<TfField>(own.Length);
                foreach (var (declaring, field) in own)
                    all.Add(new TfField("~" + field.Name, field.Type, field.Mods, field.Ref is int r ? Reference(r) : null, field.Fixed, Reference(declaring.Id)));
                return all;
            }
            int fileClass = _layout.FileClassOf(canonicalClass);
            if (fileClass == 0 || _layout.PlanOf(fileClass) is not { } plan) return null;
            var shipped = ShippedFields(canonicalClass);
            if (shipped == null) return null;
            var chain = new List<TfField>(plan.FileFields.Length);
            for (int i = 0; i < plan.FileFields.Length; i++)
            {
                var (declaring, field) = plan.FileFields[i];
                int index = plan.CanonicalIndex[i];
                if (index >= 0 && index < shipped.Count)
                {
                    // The array of a field is as long as the file declares it.
                    var canonical = field.Fixed is int length && length != shipped[index].Cnt ? shipped[index] with { Cnt = length } : shipped[index];
                    if (plan.Narrowed[i]) { chain.Add(canonical with { Wide = true }); continue; }
                    // The 2022 table keeps the legacy type reference of some fields: the file says what the field stores, and
                    // the class and field names stay those of 2022, which the decoders and the captured keys go by.
                    // Bytes follow the file; names, captured keys and what the decoders take of the field stay those of 2022.
                    if (canonical.Type == field.Type && canonical.Mods == field.Mods)
                    {
                        int? stored = field.Type == 14 ? (field.Ref is int fr ? Reference(fr) : -1) : null;
                        // A collection of a class the 2022 table does not name is read as the file names it.
                        bool collectionOfNamed = (field.Mods & 15) != 0 && _layout.IdWidth == 8 && field.Type == 14 && canonical.Ref == null && field.Ref is int;
                        if (collectionOfNamed) stored = Reference(field.Ref!.Value);
                        chain.Add(stored is int s && s != (canonical.Ref ?? -1) && ((field.Mods & 15) == 0 || collectionOfNamed) ? canonical with { FileRef = s } : canonical);
                        continue;
                    }
                }
                // "~": a field only the file has (or one of another shape) must not take the capture keys of a 2022 field of that name
                chain.Add(new TfField("~" + field.Name, field.Type, field.Mods, field.Ref is int r ? Reference(r) : null, field.Fixed,
                    Reference(declaring.Id)));
            }
            return chain;
        }
    }

    private static List<TfField>? ShippedFields(int classId)
    {
        var table = ShippedTable;
        if ((uint)classId < (uint)table.Chains.Length && Volatile.Read(ref table.Chains[classId]) is { } cached) return cached;
        if (!(table.Classes.Length > classId && table.Classes[classId] != null)) return null;
        Span<int> chain = stackalloc int[32];
        int? cur = classId;
        int count = 0;
        while (cur is int id && count < chain.Length && (uint)id < (uint)table.Classes.Length && table.Classes[id] is { } c)
        {
            chain[count++] = id;
            cur = c.Base;
        }
        var fields = new List<TfField>();
        for (int index = count - 1; index >= 0; index--)
            foreach (var field in table.Classes[chain[index]]!.Fields) fields.Add(field with { Declaring = chain[index] });
        if ((uint)classId < (uint)table.Chains.Length) Interlocked.CompareExchange(ref table.Chains[classId], fields, null);
        return fields;
    }
}
