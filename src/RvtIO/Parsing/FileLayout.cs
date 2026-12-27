namespace RvtIO.Parsing;

/// <summary>
/// How the class schema of one file relates to the Revit 2022 table the decoders were written against: built once per file
/// from the file's own schema, the shipped 2022 table and the identifier width. It answers which canonical (2022) class a class
/// of the file is, found by NAME, and, for a class, which field of the file is which field of the 2022 class, found by the name
/// of the declaring class and of the field. A decoder that walks the fields in the order of the file and keeps each value under
/// its canonical key needs nothing else; this is what replaces rewriting the bytes into the 2022 layout.
/// </summary>
/// <remarks>The matching is the one the downgrade writer's transcoder applies (a field renamed between the releases is not
/// followed, a 64-bit field takes the place of the 32-bit field of the name without "64").</remarks>
internal sealed class FileLayout
{
    /// <summary>The fields of a class of the file in the order of the file, and what each is in the canonical class.</summary>
    /// <param name="FileFields">The stored fields of the class and its bases, base class first, as the stream stores them.</param>
    /// <param name="CanonicalFields">The stored fields of the canonical class and its bases in the 2022 order.</param>
    /// <param name="CanonicalIndex">Per file field: its index in <paramref name="CanonicalFields"/>, or -1 when 2022 has no such field
    /// (a decoder reads it and drops it).</param>
    /// <param name="CanonicalPresent">Per canonical field: the file has it (false: the decoder sees an absent field, not a default).</param>
    /// <param name="Reordered">The fields both have are stored in another order.</param>
    /// <param name="Narrowed">Per file field: a 64-bit field that stands for the 32-bit canonical field.</param>
    internal sealed record Plan((SchemaClass Declaring, SchemaField Field)[] FileFields,
        (SchemaClass Declaring, SchemaField Field)[] CanonicalFields, int[] CanonicalIndex, bool[] CanonicalPresent,
        bool Reordered, bool[] Narrowed);

    private readonly Dictionary<int, SchemaClass> _file;
    private readonly Dictionary<int, SchemaClass> _canonical;
    private readonly Dictionary<int, int> _canonicalOf = new();
    private readonly Dictionary<int, int> _fileOf = new();
    // Decoders run on several threads.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, Plan?> _plans = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(int Class, int Depth), int?> _storedSizes = new();

    /// <summary>The width in bytes of an element identifier in the file (4 or 8).</summary>
    internal int IdWidth { get; }

    internal FileLayout(SchemaDocument file, SchemaDocument canonical, int idWidth)
    {
        IdWidth = idWidth;
        _file = new();
        foreach (var c in file.Classes) _file.TryAdd(c.Id, c);
        _canonical = new();
        foreach (var c in canonical.Classes) _canonical.TryAdd(c.Id, c);
        // The lowest id of a name wins, as for the rewrite.
        var byName = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var c in canonical.Classes.OrderBy(c => c.Id)) byName.TryAdd(c.Name, c.Id);
        foreach (var c in file.Classes)
            if (byName.TryGetValue(c.Name, out int id)) _canonicalOf[c.Id] = id;
        foreach (var pair in _canonicalOf.OrderBy(p => p.Key)) _fileOf.TryAdd(pair.Value, pair.Key);
    }

    /// <summary>The 2022 class number of a class of the file, or 0 when 2022 has no class of that name.</summary>
    internal int Canonical(int fileClass) => _canonicalOf.GetValueOrDefault(fileClass);

    /// <summary>The class of the file that is called after a 2022 class (the lowest number when it has several), or 0.</summary>
    internal int FileClassOf(int canonicalClass) => _fileOf.GetValueOrDefault(canonicalClass);

    /// <summary>The class of the file by its own number, whether or not 2022 has one of that name.</summary>
    internal SchemaClass? FileClass(int fileClass) => _file.GetValueOrDefault(fileClass);

    /// <summary>The stored fields of a class of the file and its bases in the order of the file, each with its declaring class.</summary>
    internal (SchemaClass Declaring, SchemaField Field)[]? OwnFields(int fileClass) => Chain(_file, fileClass);

    /// <summary>The byte length of one entry of ElementHeader.m_regenHistory as the file stores it (the fixed size of the pair class its
    /// history map holds), found through the references of the file's own classes; null when the file does not have that shape.</summary>
    internal int? RegenEntryLength() => RegenEntry()?.Length;

    /// <summary>Where the parts of one entry of ElementHeader.m_regenHistory lie in the file: the 2022 entry is the 14 bytes
    /// [other int:4][other element id:4][atom type:2][episode:4]; a later release stores the element id first, widens the int to 64 bits
    /// and keeps the episode behind the atom type. Null when the file's classes do not have that shape.</summary>
    internal RegenEntryShape? RegenEntry()
    {
        if (FileClassOf(1340) is not (> 0 and var header) || OwnFields(header) is not { } fields) return null;
        var regenRef = fields.FirstOrDefault(f => f.Field.Name == "m_regenHistory").Field?.Ref;
        if (regenRef is not int regenClass || OwnFields(regenClass) is not { Length: > 0 } regenFields
            || regenFields[0].Field.Ref is not int pairClass || OwnFields(pairClass) is not { Length: 2 } pair
            || pair[0].Field.Ref is not int infoClass || OwnFields(infoClass) is not { } info
            || StoredSize(pairClass, 0) is not int length)
            return null;
        int valueAt = -1, valueWidth = 0, keyAt = -1, keyWidth = 0, typeAt = -1, at = 0;
        foreach (var (_, f) in info)
        {
            int width = FieldWidth(f, 1) ?? 0;
            if (f.Name is "m_otherInt" or "m_otherInt64") { valueAt = at; valueWidth = width; }
            else if (f.Name == "m_otherElementId") { keyAt = at; keyWidth = width; }
            else if (f.Name == "m_nAtomType") typeAt = at;
            at += width;
        }
        // The value and the key are read as whole integers, and the atom type and the episode as two bytes inside the entry.
        return valueAt < 0 || keyAt < 0 || typeAt < 0 || valueWidth is not (4 or 8) || keyWidth is not (4 or 8)
            || typeAt + 2 > length || at + 2 > length ? null : new RegenEntryShape(length, valueAt, valueWidth, keyAt, keyWidth, typeAt, at);
    }

    /// <summary>The parts of an entry of an element header's regeneration history: its length and the offsets and widths of the
    /// value, the element id and the atom type, and the offset of the episode behind them.</summary>
    internal sealed record RegenEntryShape(int Length, int ValueAt, int ValueWidth, int KeyAt, int KeyWidth, int TypeAt, int EpisodeAt);

    // The serialized size of a class whose every stored field has a fixed width; a class reference of the history entry
    // (type 3, a two-byte atom type) is the one scalar the shared table of widths has no entry for.
    private int? StoredSize(int classId, int depth)
    {
        if (depth > 8) return null;
        // Kept per class and depth: classes that name each other many times would otherwise be sized once per path through them.
        if (_storedSizes.TryGetValue((classId, depth), out var known)) return known;
        int? total = null;
        if (Chain(_file, classId) is { } fields)
        {
            total = 0;
            foreach (var (_, f) in fields)
                if (FieldWidth(f, depth + 1) is not int width || (total += width) > TfBlockDeserializer.MaxFixedSize) { total = null; break; }
        }
        _storedSizes[(classId, depth)] = total;
        return total;
    }

    private int? FieldWidth(SchemaField f, int depth)
    {
        if (f.Mods >> 4 is not (0 or 1) || (f.Mods & 0x0F) != 0) return null;
        int? one = f.Type switch
        {
            3 => 2,
            1 or 2 => 1,
            4 or 5 or 6 => 4,
            7 or 11 => 8,
            9 => 16,
            14 when f.Ref is int r && r != 0 => StoredSize(r, depth),
            _ => null,
        };
        return one is int bytes ? TfBlockDeserializer.FixedSize(bytes, f.Fixed ?? 1) : null;
    }

    /// <summary>True when the file's schema declares the class.</summary>
    internal bool Declares(int fileClass) => _file.ContainsKey(fileClass);

    /// <summary>The field plan of a class of the file; null when 2022 has no class of that name or the chain of the file or of
    /// 2022 is broken.</summary>
    internal Plan? PlanOf(int fileClass)
    {
        return _plans.GetOrAdd(fileClass, Build);
    }

    private Plan? Build(int fileClass)
    {
        if (!_canonicalOf.TryGetValue(fileClass, out int canonicalClass)) return null;
        var source = Chain(_file, fileClass);
        var target = Chain(_canonical, canonicalClass);
        if (source == null || target == null) return null;
        var index = new Dictionary<(string, string), int>();
        for (int i = 0; i < target.Length; i++) index[(target[i].Declaring.Name, target[i].Field.Name)] = i;
        var sourceKeys = source.Select(s => (s.Declaring.Name, s.Field.Name)).ToHashSet();
        var canonicalIndex = source.Select(s => index.GetValueOrDefault((s.Declaring.Name, s.Field.Name), -1)).ToArray();
        // Revit 2024 widened some 32-bit fields to 64 bits under a new name ("m_id" became "m_id64"): a 64-bit file field takes the
        // place of the 32-bit 2022 field of the name without the "64", when the file has no field of that name.
        var narrowed = new bool[source.Length];
        for (int i = 0; i < source.Length; i++)
        {
            var (declaring, field) = source[i];
            int at = field.Name.LastIndexOf("64", StringComparison.Ordinal);
            if (canonicalIndex[i] >= 0 || field.Type != 11 || at < 0) continue;
            string legacy = field.Name.Remove(at, 2);
            if (sourceKeys.Contains((declaring.Name, legacy)) || !index.TryGetValue((declaring.Name, legacy), out int k)
                || target[k].Field.Type is not (4 or 5) || target[k].Field.Mods != field.Mods) continue;
            canonicalIndex[i] = k;
            narrowed[i] = true;
        }
        var present = target.Select(t => sourceKeys.Contains((t.Declaring.Name, t.Field.Name))).ToArray();
        for (int i = 0; i < source.Length; i++)
            if (canonicalIndex[i] >= 0) present[canonicalIndex[i]] = true;
        var kept = canonicalIndex.Where(k => k >= 0).ToArray();
        bool reordered = kept.Zip(kept.Skip(1), (a, b) => b < a).Any(x => x);
        return new Plan(source, target, canonicalIndex, present, reordered, narrowed);
    }

    private static (SchemaClass Declaring, SchemaField Field)[]? Chain(Dictionary<int, SchemaClass> classes, int id)
    {
        var order = new List<SchemaClass>();
        for (int guard = 0; id != 0 && guard < 64; guard++)
        {
            if (!classes.TryGetValue(id, out var c)) return null;
            order.Add(c);
            id = c.Base;
        }
        order.Reverse();
        return order.SelectMany(c => c.Fields.Where(f => f.Stored).Select(f => (c, f))).ToArray();
    }
}
