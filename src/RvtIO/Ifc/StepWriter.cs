using System.Globalization;
using System.Text;

namespace RvtIO.Ifc;

/// <summary>
/// Low-level IFC STEP file writer (ISO 10303-21).
/// Manages entity IDs, serialization to text, and file structure.
/// </summary>
internal class StepWriter
{
    internal readonly record struct Checkpoint(int NextId, int EntityCount, int TextLength = 0);

    private int _nextId = 1;
    private readonly List<Entity> _entities = new();

    // The attribute text of the entities, UTF-8 in blocks: one string per entity costs a header and two bytes a
    // character, and the whole file is held here until it is written (several hundred MB for a large model in a
    // 32-bit browser heap). Text longer than a block keeps its string.
    // One block fills most of a large-object section of the browser's collector (1 MiB, less its headers); a smaller block
    // that does not divide it leaves the rest of the section unused.
    private const int BlockSize = 1_000_000;
    private readonly List<byte[]> _blocks = new();
    private int _textLength;
    // Text of entities that were already written before a checkpoint can be replaced after it; a rollback does not
    // give back the space before the end of such text.
    private int _keptTextLength;

    private readonly record struct Entity(int Id, string Type, int Position, int Length, string? Text);

    /// <summary>The circular arcs a written IfcPolyline stands for, by the id of the polyline: the chords each arc was written as.
    /// A polyline without an entry has straight sides only, as far as its writer knew.</summary>
    internal Dictionary<int, IReadOnlyList<IfcExporter.ArcChordsCurrent>> PolylineArcs { get; } = new();

    /// <summary>Captures the append-only writer state so a caller can inspect the exact
    /// representation it produced and then discard that whole attempted product.</summary>
    internal Checkpoint CreateCheckpoint() => new(_nextId, _entities.Count, _textLength);

    internal void Rollback(Checkpoint checkpoint)
    {
        if (checkpoint.NextId < 1 || checkpoint.NextId > _nextId
            || checkpoint.EntityCount < 0 || checkpoint.EntityCount > _entities.Count
            || checkpoint.TextLength < 0 || checkpoint.TextLength > _textLength)
            throw new ArgumentOutOfRangeException(nameof(checkpoint));

        _entities.RemoveRange(checkpoint.EntityCount,
            _entities.Count - checkpoint.EntityCount);
        _textLength = Math.Max(checkpoint.TextLength, _keptTextLength);
        _nextId = checkpoint.NextId;
        // the ids from here on are given out again
        foreach (int id in PolylineArcs.Keys.Where(id => id >= checkpoint.NextId).ToList()) PolylineArcs.Remove(id);
    }

    public int NextId() => _nextId++;

    /// <summary>Rewrites the attribute text of every entity written so far.</summary>
    internal void RewriteArguments(Func<string, string, string> rewrite)
    {
        for (int i = 0; i < _entities.Count; i++)
        {
            var entity = _entities[i];
            string args = ArgsOf(entity);
            string rewritten = rewrite(entity.Type, args);
            if (!ReferenceEquals(rewritten, args) && rewritten != args) ReplaceArgs(i, rewritten);
        }
    }

    /// <summary>Add an entity and return its #ID.</summary>
    public int Add(string type, string args)
    {
        int id = _nextId++;
        _entities.Add(Store(id, type, args));
        return id;
    }

    internal int EntityCount => _entities.Count;

    internal (int Id, string Type, string Args) EntityAt(int index)
    {
        var entity = _entities[index];
        return (entity.Id, entity.Type, ArgsOf(entity));
    }

    /// <summary>The id of the entity at a place, without its attribute text.</summary>
    internal int IdAt(int index) => _entities[index].Id;

    /// <summary>The class of the entity at a place, without its attribute text.</summary>
    internal string TypeAt(int index) => _entities[index].Type;

    /// <summary>Whether the attribute text of the entity at a place starts with a quote: a GlobalId or another string.</summary>
    internal bool ArgsStartWithQuote(int index)
    {
        var entity = _entities[index];
        return entity.Text != null ? entity.Text.Length > 0 && entity.Text[0] == '\'' : entity.Length > 0 && TextOf(entity)[0] == (byte)'\'';
    }

    /// <summary>The text between the first two quotes when the attribute text starts with a quote and has a second one,
    /// as <c>args[1..end]</c> of the decoded text; null otherwise.</summary>
    internal string? LeadingStringAt(int index)
    {
        var entity = _entities[index];
        if (entity.Text != null)
        {
            string args = entity.Text;
            return args.Length > 2 && args[0] == '\'' && args.IndexOf('\'', 1) is int end and > 0 ? args[1..end] : null;
        }
        var text = TextOf(entity);
        if (text.Length <= 2 || text[0] != (byte)'\'') return null;
        int close = text[1..].IndexOf((byte)'\'');
        return close < 0 ? null : Encoding.UTF8.GetString(text.Slice(1, close));
    }

    /// <summary>The 22 characters between a quote at the start of the attribute text and a quote after them, as a GlobalId
    /// is written; null when the text does not start so.</summary>
    internal string? GlobalIdAt(int index)
    {
        var entity = _entities[index];
        if (entity.Text != null) return GlobalIdOf(entity.Text);
        var text = TextOf(entity);
        if (text.Length < 24 || text[0] != (byte)'\'') return null;
        // GlobalId characters are ASCII; other text is compared character by character
        if (System.Text.Ascii.IsValid(text[1..23])) return text[23] == (byte)'\'' ? Encoding.ASCII.GetString(text[1..23]) : null;
        return GlobalIdOf(Encoding.UTF8.GetString(text));
    }

    private static string? GlobalIdOf(string args) => args.Length >= 24 && args[0] == '\'' && args[23] == '\'' ? args[1..23] : null;

    /// <summary>The ids after each <c>#</c> in the attribute text of the entity at a place, in order.</summary>
    internal List<int> ReferencesAt(int index)
    {
        var entity = _entities[index];
        var references = new List<int>();
        if (entity.Text != null)
        {
            string args = entity.Text;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] != '#') continue;
                int j = i + 1, value = 0;
                while (j < args.Length && args[j] is >= '0' and <= '9') value = value * 10 + (args[j++] - '0');
                if (j > i + 1) references.Add(value);
                i = j - 1;
            }
            return references;
        }
        var text = TextOf(entity);
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != (byte)'#') continue;
            int j = i + 1, value = 0;
            while (j < text.Length && text[j] is >= (byte)'0' and <= (byte)'9') value = value * 10 + (text[j++] - '0');
            if (j > i + 1) references.Add(value);
            i = j - 1;
        }
        return references;
    }

    /// <summary>Replaces the attribute list of an already written entity.</summary>
    internal void ReplaceArgs(int index, string args) => Replace(index, _entities[index].Type, args);

    /// <summary>Replaces the class and the attribute list of an already written entity.</summary>
    internal void ReplaceEntity(int index, string type, string args) => Replace(index, type, args);

    private void Replace(int index, string type, string args)
    {
        var entity = _entities[index];
        int length = Encoding.UTF8.GetByteCount(args);
        if (entity.Text == null && length <= entity.Length)
        {
            // most rewrites shorten the text or keep its length: they take the place of the old text
            Encoding.UTF8.GetBytes(args, _blocks[entity.Position / BlockSize].AsSpan(entity.Position % BlockSize, length));
            _entities[index] = entity with { Type = type, Length = length };
            return;
        }
        _entities[index] = Store(entity.Id, type, args);
        _keptTextLength = _textLength;
    }

    /// <summary>Permutes entities among the given places: the entity now at <c>sources[k]</c> is written at <c>places[k]</c>.
    /// The ids stay with their entities, so every reference remains valid (STEP allows forward references).</summary>
    internal void PlaceEntities(IReadOnlyList<int> places, IReadOnlyList<int> sources)
    {
        if (places.Count != sources.Count || !places.Order().SequenceEqual(sources.Order()))
            throw new ArgumentException("sources must be a permutation of places", nameof(sources));
        var moved = sources.Select(source => _entities[source]).ToArray();
        for (int k = 0; k < places.Count; k++) _entities[places[k]] = moved[k];
    }

    /// <summary>Removes the entities with the given ids; nothing may reference them any more.</summary>
    internal void RemoveEntities(IReadOnlySet<int> ids) => _entities.RemoveAll(entity => ids.Contains(entity.Id));

    /// <summary>Add an entity with a pre-assigned ID.</summary>
    public void AddWithId(int id, string type, string args)
    {
        _entities.Add(Store(id, type, args));
    }

    private Entity Store(int id, string type, string args)
    {
        int length = Encoding.UTF8.GetByteCount(args);
        if (length > BlockSize) return new Entity(id, type, 0, length, args);
        int offset = _textLength % BlockSize;
        if (_textLength > 0 && offset + length > BlockSize)
        {
            // the text of an entity stays within one block
            _textLength += BlockSize - offset;
            offset = 0;
        }
        int block = _textLength / BlockSize;
        if (block == _blocks.Count) _blocks.Add(new byte[BlockSize]);
        Encoding.UTF8.GetBytes(args, _blocks[block].AsSpan(offset, length));
        int position = _textLength;
        _textLength += length;
        return new Entity(id, type, position, length, null);
    }

    private ReadOnlySpan<byte> TextOf(in Entity entity) =>
        _blocks[entity.Position / BlockSize].AsSpan(entity.Position % BlockSize, entity.Length);

    private string ArgsOf(in Entity entity) => entity.Text ?? Encoding.UTF8.GetString(TextOf(entity));

    /// <summary>Write complete IFC STEP file to stream.</summary>
    public void WriteTo(TextWriter w, string fileName, string schema, string description, string application,
        string organization = "", DateTimeOffset? timestamp = null)
    {
        var now = (timestamp?.UtcDateTime ?? DateTime.UtcNow).ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);

        w.WriteLine("ISO-10303-21;");
        w.WriteLine("HEADER;");
        w.WriteLine($"FILE_DESCRIPTION(('{Escape(description)}'),'2;1');");
        w.WriteLine($"FILE_NAME('{Escape(fileName)}','{now}',(''),('{Escape(organization)}'),'{Escape(application)}','RvtIO','');");
        w.WriteLine($"FILE_SCHEMA(('{schema}'));");
        w.WriteLine("ENDSEC;");
        w.WriteLine("DATA;");

        var chars = new char[BlockSize];
        var number = new char[11];
        foreach (var entity in _entities)
        {
            w.Write('#');
            entity.Id.TryFormat(number, out int digits, default, CultureInfo.InvariantCulture);
            w.Write(number, 0, digits);
            w.Write('=');
            w.Write(entity.Type);
            w.Write('(');
            if (entity.Text != null) w.Write(entity.Text);
            else w.Write(chars, 0, Encoding.UTF8.GetChars(TextOf(entity), chars));
            w.WriteLine(");");
        }

        w.WriteLine("ENDSEC;");
        w.WriteLine("END-ISO-10303-21;");
    }

    public static string Ref(int id) => $"#{id}";

    internal static string RefList(int id) => $"(#{id})";

    // Avoid a string per vertex and the intermediate join on the common polygon paths.
    // Resolving a point can write an entity, so evaluate each occurrence exactly once, in order.
    internal static string RefList<T>(IReadOnlyList<T> items, Func<T, int> resolve) => items.Count switch
    {
        1 => RefList(resolve(items[0])),
        3 => $"(#{resolve(items[0])},#{resolve(items[1])},#{resolve(items[2])})",
        4 => $"(#{resolve(items[0])},#{resolve(items[1])},#{resolve(items[2])},#{resolve(items[3])})",
        _ => OtherRefs(items, resolve)
    };

    private static string OtherRefs<T>(IReadOnlyList<T> items, Func<T, int> resolve) =>
        List(items.Select(item => Ref(resolve(item))));

    public static string Str(string? s) => s == null ? "$" : $"'{Escape(s)}'";

    /// <summary>A length given in millimetres, written in metres by moving the decimal point of its 17
    /// significant digits three places. The millimetre value is computed as the double feet * 304.8 and printed with 17
    /// digits; this reproduces those digits exactly instead of re-rounding the value in metres.</summary>
    public static string RealFromMillimetres(double millimetres)
    {
        decimal metres = decimal.Parse(millimetres.ToString("G17", CultureInfo.InvariantCulture),
            NumberStyles.Float, CultureInfo.InvariantCulture) / 1000m;
        string text = metres.ToString("0.############################", CultureInfo.InvariantCulture);
        return text.Contains('.') ? text : text + ".";
    }

    public static string Real(double v) => Real(v, "G15");

    /// <summary>A real written with the 17 significant digits that identify the double, trailing zeros dropped (the
    /// printf %.17g digits), a three-digit signed exponent when the value needs one (1.0000000000000001E-005) and a
    /// decimal point after an integer part (100.). Used for quantities and property values, which are not rounded.</summary>
    public static string RealExact(double v)
    {
        string value = v.ToString("G17", CultureInfo.InvariantCulture);
        int exponentIndex = value.IndexOf('E');
        if (exponentIndex < 0) return value.Contains('.') ? value : value + ".";
        string mantissa = value[..exponentIndex];
        if (!mantissa.Contains('.')) mantissa += ".0";
        string digits = value[(exponentIndex + 2)..].PadLeft(3, '0');
        return mantissa + "E" + value[exponentIndex + 1] + digits;
    }

    internal static string Real(double v, string format)
    {
        string value = v.ToString(format, CultureInfo.InvariantCulture);
        int exponentIndex = value.IndexOfAny(['E', 'e']);
        if (exponentIndex >= 0)
        {
            string mantissa = value[..exponentIndex];
            if (!mantissa.Contains('.')) mantissa += ".0";
            return mantissa + value[exponentIndex..];
        }
        return value.Contains('.') ? value : value + ".";
    }

    public static string Enum(string v) => $".{v}.";

    public static string List(params string[] items) => $"({string.Join(",", items)})";

    public static string List(IEnumerable<string> items) => $"({string.Join(",", items)})";

    public static string Null => "$";

    public static string Star => "*";

    /// <summary>The inverse of <see cref="Str"/> for the text between the quotes: '' and \\
    /// become one character, \X\hh a Latin-1 character and \X2\hhhh...\X0\ runs become UTF-16 code units. Null for text
    /// <see cref="Str"/> never writes.</summary>
    internal static string? Unescape(string escaped)
    {
        var sb = new StringBuilder(escaped.Length);
        for (int i = 0; i < escaped.Length; i++)
        {
            char c = escaped[i];
            if (c == '\'')
            {
                if (i + 1 >= escaped.Length || escaped[i + 1] != '\'') return null;
                sb.Append('\''); i++;
            }
            else if (c != '\\') sb.Append(c);
            else if (escaped.AsSpan(i).StartsWith("\\\\")) { sb.Append('\\'); i++; }
            else if (escaped.AsSpan(i).StartsWith("\\X\\"))
            {
                if (i + 5 > escaped.Length
                    || !byte.TryParse(escaped.AsSpan(i + 3, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte latin1))
                    return null;
                sb.Append((char)latin1);
                i += 4;
            }
            else if (escaped.AsSpan(i).StartsWith("\\X2\\"))
            {
                int end = escaped.IndexOf("\\X0\\", i + 4, StringComparison.Ordinal);
                if (end < 0 || (end - i - 4) % 4 != 0) return null;
                for (int k = i + 4; k < end; k += 4)
                {
                    if (!ushort.TryParse(escaped.AsSpan(k, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort unit))
                        return null;
                    sb.Append((char)unit);
                }
                i = end + 3;
            }
            else return null;
        }
        return sb.ToString();
    }

    private static string Escape(string s)
    {
        var sb = new StringBuilder(s.Length);
        bool inUnicode = false;
        foreach (char c in s)
        {
            if (c < 0x100 && (c > 0x7E || c < 0x20))
            {
                // A control or ISO 8859-1 character is one byte, \X\HH (the Revit exporter writes it so); it also ends a run of characters above it
                if (inUnicode) { sb.Append("\\X0\\"); inUnicode = false; }
                sb.Append("\\X\\").Append(((int)c).ToString("X2"));
            }
            else if (c > 0x7E || c < 0x20)
            {
                // Beyond Latin-1: use IFC extended encoding \X2\XXXX\X0\
                if (!inUnicode) { sb.Append("\\X2\\"); inUnicode = true; }
                sb.Append(((int)c).ToString("X4"));
            }
            else
            {
                if (inUnicode) { sb.Append("\\X0\\"); inUnicode = false; }
                if (c == '\\') sb.Append("\\\\");
                else if (c == '\'') sb.Append("''");
                else sb.Append(c);
            }
        }
        if (inUnicode) sb.Append("\\X0\\");
        return sb.ToString();
    }
}
