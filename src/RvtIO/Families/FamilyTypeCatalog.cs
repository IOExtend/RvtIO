using System.Globalization;
using System.Text;
using OpenMcdf;
using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Writing;

namespace RvtIO.Families;

/// <summary>The type catalogue of a family, as read: its rows, why it was not read as a whole, the family read with the types of
/// the rows and where each row is among them (-1 for a refused one).</summary>
internal sealed record FamilyCatalog(IReadOnlyList<RvtCatalogType>? Types, string? Error, FamilyData? Data,
    IReadOnlyList<int> TypeIndex);

/// <summary>Reads a type catalogue (the .txt beside a family file) and makes the type Revit would load from each row: the saved
/// type with the cells put over it and the formulas of the family calculated. Whatever is not established is refused.</summary>
internal static class FamilyTypeCatalog
{
    internal sealed record Column(string Name, string Spec, string Unit);

    internal sealed record Row(string Name, IReadOnlyList<string> Cells);

    /// <param name="Columns">The columns after that of the type names.</param>
    /// <param name="Rows">The rows with anything in them.</param>
    /// <param name="EightBit">The text is not Unicode: it was taken to be in code page 1251.</param>
    internal sealed record Table(IReadOnlyList<Column> Columns, IReadOnlyList<Row> Rows, bool EightBit);

    private const double MetresPerFoot = 0.3048;

    // Columns that name a built-in parameter, by the Russian and the English caption of it. No other caption is known.
    private static readonly Dictionary<string, BuiltInParameter> Captions = new(StringComparer.Ordinal)
    {
        ["Площадь сечения"] = BuiltInParameter.STRUCTURAL_SECTION_AREA, ["Section Area"] = BuiltInParameter.STRUCTURAL_SECTION_AREA,
        ["Примерная ширина"] = BuiltInParameter.FAMILY_ROUGH_WIDTH_PARAM, ["Rough Width"] = BuiltInParameter.FAMILY_ROUGH_WIDTH_PARAM,
        ["Примерная высота"] = BuiltInParameter.FAMILY_ROUGH_HEIGHT_PARAM, ["Rough Height"] = BuiltInParameter.FAMILY_ROUGH_HEIGHT_PARAM,
        ["Комментарии к типоразмеру"] = BuiltInParameter.ALL_MODEL_TYPE_COMMENTS,
        ["Type Comments"] = BuiltInParameter.ALL_MODEL_TYPE_COMMENTS,
        ["Описание"] = BuiltInParameter.ALL_MODEL_DESCRIPTION, ["Description"] = BuiltInParameter.ALL_MODEL_DESCRIPTION,
    };

    /// <summary>The catalogue of the family <paramref name="ownerId"/>, whose own types and relations are in
    /// <see cref="RevitFileInfo.Family"/>; neither they nor <paramref name="info"/> are changed.</summary>
    internal static FamilyCatalog Read(RootStorage root, RevitFileInfo info, ElementIdMap? ids, long ownerId,
        IReadOnlyDictionary<ulong, int>? currentCopies, byte[] bytes)
    {
        static FamilyCatalog Unread(string why) => new(null, why, null, []);
        var (table, error) = Parse(bytes);
        if (table == null) return Unread(error!);
        var family = info.Family;
        try
        {
            // A family may be saved with no type of its own, for the catalogue to give them: what its parameters hold is then the
            // state the file stores the shape of.
            if (family is { Types: null, TypesError: null }
                && FamilyRecordReader.ReadTypes(root, ownerId, ids, currentCopies, nameless: true).Types is { } nameless)
                family = FamilyRecordReader.Read(root, info, ids, ownerId, currentCopies, catalog: nameless);
            if (family?.Types is not { Types.Count: > 0 } types)
                return Unread("The types of the family were not read, so the catalogue has no type to stand on.");
            var (formulas, unread) = FamilyFormulas.Read(root, ownerId, ids, currentCopies, 0);
            var made = formulas == null
                ? Refused(table, new("unsupported-construct", "the formulas of the family were not read: " + unread))
                : Synthesize(table, types, formulas, info.Elements, family.Records,
                    id => ids == null ? id is > 0 and <= int.MaxValue ? (int)id : null : ids.TryGetKey(id, out int key) ? key : null,
                    info.GetSourceElementId);
            if (made.Added.Count == 0) return new(made.Rows, made.Error, null, made.TypeIndex);
            var data = FamilyRecordReader.Read(root, info, ids, ownerId, currentCopies,
                catalog: Extended(types, made.Added));
            return Handed(made, data);
        }
        catch (Exception ex) when (ex is RvtWriteRefusedException || MalformedInput.Is(ex)) { return Unread(ex.Message); }
    }

    /// <summary>The catalogue of the rows made and the family read for their types, which is given the measured parameters the
    /// rows have as saved: the file does not say which they are.</summary>
    internal static FamilyCatalog Handed(Made made, FamilyData? data)
    {
        if (data != null) data.AssumedMeasured = made.Measured;
        return new(made.Rows, made.Error, data, made.TypeIndex);
    }

    internal sealed record Made(IReadOnlyList<RvtCatalogType> Rows, string? Error, IReadOnlyList<RvtFamilyType> Added,
        IReadOnlyList<int> TypeIndex)
    {
        /// <summary>The measured parameters the rows are given as the saved type has them.</summary>
        public IReadOnlySet<int> Measured { get; init; } = new HashSet<int>();
    }

    private static Made Refused(Table table, RvtFamilyRefusal why) =>
        new([.. table.Rows.Select(row => new RvtCatalogType(row.Name, null, why))], $"{why.Code}: {why.Detail}", [],
            [.. table.Rows.Select(_ => -1)]);

    /// <summary>The stored types with those of the rows after them: a parameter is alike in them only where every one of them
    /// has the value of the saved type.</summary>
    internal static RvtFamilyTypes Extended(RvtFamilyTypes types, IReadOnlyList<RvtFamilyType> added)
    {
        var saved = types.Types[types.CurrentIndex].Parameters.ToDictionary(parameter => parameter.Id);
        var alike = added.Select(type => (IReadOnlySet<long>)type.Parameters
            .Where(parameter => saved.TryGetValue(parameter.Id, out var held)
                && types.AlikeSaved.ElementAtOrDefault(types.CurrentIndex)?.Contains(parameter.Id) == true && Same(parameter, held))
            .Select(parameter => (long)parameter.Id).ToHashSet()).ToList();
        return new RvtFamilyTypes(types.CurrentIndex, [.. types.Types, .. added])
        {
            StoredAlike = types.StoredAlike.Where(id => alike.All(set => set.Contains(id))).ToHashSet(),
            AlikeSaved = [.. types.AlikeSaved, .. alike],
        };
    }

    // Exact: a value that is only close to the saved one is another value, and the saved geometry is not its geometry. A value
    // that the printed cell shows to be the saved one is the saved parameter itself (see Given).
    private static bool Same(Parameter parameter, Parameter held) => ReferenceEquals(parameter, held) || Equals(parameter.Value, held.Value);

    private static bool Close(double a, double b) => Math.Abs(a - b) <= 1e-9 * Math.Max(1, Math.Abs(b));

    /// <summary>The columns and rows of the text of a catalogue, or why it is not one.</summary>
    internal static (Table? Table, string? Error) Parse(byte[] bytes)
    {
        string text;
        bool eightBit = false;
        try
        {
            text = bytes switch
            {
                [0xFF, 0xFE, ..] => new UnicodeEncoding(false, false, true).GetString(bytes, 2, bytes.Length - 2),
                [0xFE, 0xFF, ..] => new UnicodeEncoding(true, false, true).GetString(bytes, 2, bytes.Length - 2),
                [0xEF, 0xBB, 0xBF, ..] => new UTF8Encoding(false, true).GetString(bytes, 3, bytes.Length - 3),
                _ => new UTF8Encoding(false, true).GetString(bytes),
            };
        }
        catch (ArgumentException) when (bytes is not ([0xFF, 0xFE, ..] or [0xFE, 0xFF, ..] or [0xEF, 0xBB, 0xBF, ..]))
        {
            // The file does not say its code page. That of the machines these catalogues are written on is assumed; a caller who
            // knows another passes UTF-8.
            text = CodePagesEncodingProvider.Instance.GetEncoding(1251)!.GetString(bytes);
            eightBit = true;
        }
        catch (ArgumentException) { return (null, "The catalogue is not text in the encoding its byte order mark names."); }

        if (text is not [',' or ';' or '|', ..])
            return (null, "The header of a catalogue starts with its delimiter (a comma, a semicolon or a vertical bar).");
        char delimiter = text[0];
        var records = new List<List<string>>();
        var record = new List<string>();
        var cell = new StringBuilder();
        bool quoted = false, closed = false;
        for (int i = 0; i <= text.Length; i++)
        {
            if (quoted)
            {
                if (i == text.Length) return (null, "A quoted cell of the catalogue is not closed.");
                if (text[i] != '"') cell.Append(text[i]);
                else if (i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                else (quoted, closed) = (false, true);
                continue;
            }
            char c = i < text.Length ? text[i] : '\n';
            if (c == delimiter || c is '\r' or '\n')
            {
                // A type name that is not quoted writes one quote as two all the same.
                record.Add(record.Count == 0 && !closed ? cell.ToString().Replace("\"\"", "\"") : cell.ToString());
                cell.Clear();
                closed = false;
                if (c == delimiter) continue;
                if (record.Any(value => value.Length > 0)) records.Add(record);
                record = [];
            }
            else if (closed) return (null, "A quoted cell of the catalogue goes on after its closing quote.");
            else if (c == '"' && cell.Length == 0) quoted = true;
            else cell.Append(c);
        }

        if (records is not [{ Count: > 1 } header, ..])
            return (null, "The catalogue has no header that names parameters.");
        var columns = new List<Column>();
        foreach (string named in header.Skip(1))
        {
            if (named.Split("##") is not [{ Length: > 0 } name, var spec, var unit])
                return (null, $"The column \"{named}\" is not written as name##type##units.");
            columns.Add(new(name, spec.ToUpperInvariant(), unit.ToUpperInvariant()));
        }
        if (records.Count == 1) return (null, "The catalogue lists no type.");
        return (new(columns, [.. records.Skip(1).Select(row => new Row(row[0], row.Skip(1).ToArray()))], eightBit), null);
    }

    // What the cells of one column go to.
    private sealed record Target(Column Column, Parameter Saved, double Factor, ElementValues? Elements)
    {
        public int Key => Saved.Id;
    }

    // The elements a cell of a column of elements may name, by what it writes for them; none for a column of images, which shape
    // nothing and are left out.
    private sealed record ElementValues(ILookup<string, int>? Named);

    // A cell as it was read: the number as printed and how far the parameter's value may be from it.
    private readonly record struct Printed(double Number, double Tolerance);

    /// <summary>The types of the rows of <paramref name="table"/> over the saved type of <paramref name="types"/>.</summary>
    /// <param name="table">The catalogue.</param>
    /// <param name="types">The stored types of the family.</param>
    /// <param name="formulas">The parameters of the family with their formulas.</param>
    /// <param name="elements">The elements of the document, which a cell may name.</param>
    /// <param name="records">The relations of the family, which say what its geometry reads; null when not read.</param>
    /// <param name="keyOf">The element key of an id of the file.</param>
    /// <param name="sourceOf">The id in the file of an element key.</param>
    internal static Made Synthesize(Table table, RvtFamilyTypes types, FamilyFormulas formulas, IReadOnlyList<Element> elements,
        FamilyRecords? records, Func<long, int?> keyOf, Func<int, long> sourceOf)
    {
        var saved = types.Types[types.CurrentIndex];
        var savedById = saved.Parameters.ToDictionary(parameter => parameter.Id);
        var declarations = new Dictionary<int, FamilyFormulas.Row>();
        foreach (var row in formulas.Declarations.Values)
            if ((row.Id < 0 ? row.Id >= int.MinValue ? (int)row.Id : null : keyOf(row.Id)) is int key) declarations.TryAdd(key, row);
        var driven = declarations.Where(pair => pair.Value.Formula != null).Select(pair => pair.Key).ToHashSet();

        // What the geometry of the family reads; what it shows and the materials it gives are among it.
        HashSet<long>? used = null;
        if (records?.UsedParameters is { } named)
        {
            used = [.. named, .. records.Associations.Select(association => association.FamilyParameterId)];
            foreach (var symbol in records.Symbols ?? [])
                used.UnionWith((symbol.OriginalAssociations ?? symbol.Associations).Select(association => association.FamilyParameterId));
        }
        var drivingBy = new Dictionary<int, bool>();
        bool Drives(int key)
        {
            if (used == null || !declarations.TryGetValue(key, out var row)) return true;
            if (drivingBy.TryGetValue(key, out bool known)) return known;
            bool Read(long source) => used.Contains(source) || keyOf(source) is int held && used.Contains(held);
            return drivingBy[key] = Read(row.Id) || formulas.CalculatedFrom(row.Id) is not { } calculated || calculated.Any(Read);
        }

        // Revit warns about a column that names no parameter and ignores it. A parameter that differs from the column only in
        // case or spaces may be taken for it: unless every cell repeats what it stores, it must shape nothing, and its value in
        // a row is not known. With no such parameter the column may name an unread family definition or a stored built-in
        // under an unknown caption. The family must read none that could take the column, and their values in a row are not known.
        var captioned = Captions.Values.Select(builtIn => (int)builtIn).ToHashSet();
        var unsure = new HashSet<int>();
        // An 8-bit text was taken to be in code page 1251. Only a Cyrillic column that is exactly the name of a parameter or a
        // known caption shows that it was written in it; in another code page every letter outside ASCII is another one.
        bool codePageUnsure = table.EightBit && !table.Columns.Any(column =>
            column.Name.Any(letter => letter is >= '\u0400' and <= '\u04FF')
            && (Captions.ContainsKey(column.Name) || declarations.Any(pair => pair.Key > 0 && pair.Value.Name == column.Name)));
        static bool Foreign(string text) => text.Any(letter => letter > '\x7F');
        bool Passed(int column)
        {
            if (used == null) return false;
            var (written, spec, unit) = table.Columns[column];
            // A name that may not be what was written cannot be said to name nothing.
            if (codePageUnsure && Foreign(written)) return false;
            var near = declarations.Where(pair => string.Equals(pair.Value.Name?.Trim(), written.Trim(), StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (near.Count == 0)
            {
                foreach (var held in savedById.Values)
                {
                    long source = sourceOf(held.Id);
                    // An uncaptioned built-in can take a measure only when it is numeric.
                    bool possible = source > 0 ? string.IsNullOrWhiteSpace(declarations.GetValueOrDefault(held.Id)?.Name)
                        : source < 0 && !captioned.Contains(held.Id)
                        && (spec is "OTHER" or "" && unit.Length == 0 || held.StorageType is StorageType.Double or StorageType.Integer);
                    if (!possible) continue;
                    if (used.Contains(held.Id) || used.Contains(source) || formulas.Reads(source)) return false;
                    unsure.Add(held.Id);
                }
                return true;
            }
            foreach (var (key, declared) in near)
            {
                if (savedById.GetValueOrDefault(key) is { } held
                    && table.Rows.All(row => Repeats(row.Cells.ElementAtOrDefault(column), held, declared.SpecType))) continue;
                if (Drives(key) || formulas.Reads(declared.Id)) return false;
                unsure.Add(key);
            }
            return true;
        }

        var (targets, unknown) = Targets(table, types, declarations, savedById, elements, Passed);
        if (targets == null) return Refused(table, new("catalog-column", unknown!));

        // A measured value that shapes the type is the saved one where the dimension it labels stands between places that the row
        // does not move, which the computation of each row checks (FamilyModel.Measured).
        var measuredAsSaved = declarations.Where(pair => pair.Value.Reporting
                && (formulas.Reads(pair.Value.Id)
                    || records?.Associations.Any(association => association.FamilyParameterId == pair.Key) == true)
                && savedById.GetValueOrDefault(pair.Key)?.Value is double value
                && records?.Dimensions.Where(dimension => dimension.ParameterIds.Contains(pair.Key)).ToList() is { Count: > 0 } labelled
                && labelled.All(dimension => !dimension.IsAlignment && dimension is { References.Count: 2, SegmentValues: [var drawn] }
                    && Close(drawn, value)))
            .Select(pair => pair.Key).ToHashSet();
        if (formulas.Reporting.FirstOrDefault(id => formulas.Reads(id) && !(keyOf(id) is int key && measuredAsSaved.Contains(key)))
                is var measured && measured != 0)
            return Refused(table, new("underdetermined", "a formula reads the measured parameter " + Invariant(measured)));

        // The formulas of the family have to give the saved type what it stores.
        var (numbers, texts, refusal) = Evaluate(formulas, savedById, keyOf, sourceOf, asciiKeys: false);
        if (numbers == null) return Refused(table, refusal!);
        foreach (int key in driven)
        {
            if (!savedById.TryGetValue(key, out var held)) continue;
            long source = declarations[key].Id;
            bool reproduced = held.StorageType switch
            {
                StorageType.String => texts.GetValueOrDefault(source) == (held.Value as string ?? ""),
                StorageType.Double => numbers.TryGetValue(source, out double given) && held.Value is double stored && Close(given, stored),
                StorageType.Integer => numbers.TryGetValue(source, out double whole) && held.Value is int count && whole == count,
                StorageType.ElementId => numbers.TryGetValue(source, out double element) && ElementId(element) == held.AsElementId64(),
                _ => true,
            };
            if (!reproduced)
                return Refused(table, new("saved-state-mismatch",
                    $"the formula of {declarations[key].Name} does not give what the saved type stores"));
        }

        // A formula or the geometry gives such a parameter another value in a row, which is not known: the row cannot say it is as saved.
        if (driven.Concat(declarations.Where(pair => pair.Value.Reporting).Select(pair => pair.Key))
                .FirstOrDefault(key => used?.Contains(key) == true && (savedById.GetValueOrDefault(key)?.StorageType ?? StorageType.None) == StorageType.None)
                is var unvalued && unvalued != 0)
            return Refused(table, new("underdetermined", "the value of the calculated parameter " + Invariant(unvalued) + " is not known"));

        // Which type Revit puts the cells of a row over has not been measured: it has to be the same whichever it is.
        var listed = targets.OfType<Target>().Select(target => target.Key).ToHashSet();
        var reporting = declarations.Where(pair => pair.Value.Reporting).Select(pair => pair.Key).ToHashSet();
        // StoredAlike tolerates small differences in reals; a formula can magnify even those differences.
        bool SameBaseValue(Parameter parameter) => types.StoredAlike.Contains(parameter.Id)
            && (parameter.StorageType != StorageType.Double || parameter.Value is double value
                && savedById.GetValueOrDefault(parameter.Id)?.Value is double savedValue
                && BitConverter.DoubleToInt64Bits(value) == BitConverter.DoubleToInt64Bits(savedValue));
        if (types.Types.SelectMany(type => type.Parameters).FirstOrDefault(parameter => !listed.Contains(parameter.Id)
                && !driven.Contains(parameter.Id) && !reporting.Contains(parameter.Id) && !SameBaseValue(parameter)) is { } unlike)
            return Refused(table, new("catalog-base",
                $"the stored types differ in {unlike.Definition.Name ?? Invariant(unlike.Id)}, which the catalogue does not list"));

        // Two rows of one name that say different things: which of them Revit loads is not known.
        var twice = table.Rows.GroupBy(row => row.Name, StringComparer.Ordinal)
            .Where(group => group.Skip(1).Any(row => !row.Cells.SequenceEqual(group.First().Cells)))
            .Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
        var rows = new List<RvtCatalogType>(table.Rows.Count);
        var added = new List<RvtFamilyType>();
        var index = new List<int>(table.Rows.Count);
        foreach (var row in table.Rows)
        {
            var (type, why) = twice.Contains(row.Name)
                ? (null, new RvtFamilyRefusal("catalog-value", "two rows of this name differ"))
                : Synthesized(row);
            rows.Add(new(row.Name, type, why));
            index.Add(type == null ? -1 : types.Types.Count + added.Count);
            if (type != null) added.Add(type);
        }
        return new(rows, null, added, index) { Measured = measuredAsSaved };

        (RvtFamilyType?, RvtFamilyRefusal?) Synthesized(Row row)
        {
            static (RvtFamilyType?, RvtFamilyRefusal?) No(string detail) => (null, new("catalog-value", detail));
            if (row.Name.Length == 0) return No("a row without a type name");
            if (row.Cells.Count != table.Columns.Count)
                return No($"the row has {row.Cells.Count + 1} cells and the header {table.Columns.Count + 1}");
            var values = new Dictionary<int, Parameter>(savedById);
            var cells = new Dictionary<int, Printed>();
            for (int column = 0; column < targets.Count; column++)
            {
                if (targets[column] is not { } target || reporting.Contains(target.Key)) continue;
                string cell = row.Cells[column], name = target.Column.Name;
                var held = target.Saved;
                bool formula = driven.Contains(target.Key);
                if (cell.Length == 0)
                {
                    if (formula) continue;
                    // A comment or a description shapes nothing, declared or not.
                    if (Shapes(target.Key))
                        return No($"no value for {name}, which the family reads");
                    // An empty cell of a text is the empty text; a number or an element has none.
                    values[target.Key] = Given(held, held.StorageType == StorageType.String ? "" : null);
                    continue;
                }
                object? value;
                // Half of the last printed digit of a real number, in internal units.
                double half = 0;
                if (target.Elements is { } named)
                {
                    if (named.Named == null) value = null;
                    // A match under the assumed code page can name a different element from the one written.
                    else if (codePageUnsure && Foreign(cell)) return No($"{name}: the code page of \"{cell}\" is not known");
                    else if (named.Named[cell].ToArray() is [var only]) value = only;
                    else return No($"{name}: \"{cell}\" does not name one element of the file");
                }
                else if (held.StorageType == StorageType.String)
                {
                    value = cell;
                    // Such a text is not known, unless it is the one the saved type stores.
                    if (codePageUnsure && Foreign(cell) && cell != held.Value as string)
                    {
                        if (Shapes(target.Key)) return No($"{name}: the code page of \"{cell}\" is not known");
                        value = null;
                    }
                }
                else
                {
                    // A number is written with a point; a comma is not read as one or the other.
                    if (!double.TryParse(cell, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) || !double.IsFinite(number))
                        return No($"{name}: \"{cell}\" is not a number");
                    if (held.StorageType == StorageType.Integer)
                    {
                        // A count is read from its digits: a decimal that rounds to a whole number is not one.
                        if (!int.TryParse(cell, WholeStyles, CultureInfo.InvariantCulture, out int count))
                            return No($"{name}: \"{cell}\" is not a whole number");
                        if (count is not (0 or 1) && declarations.GetValueOrDefault(target.Key)?.YesNo == true)
                            return No($"{name}: \"{cell}\" is neither yes (1) nor no (0)");
                        value = count;
                    }
                    else
                    {
                        // The unit can take a finite number past every number that is stored.
                        double converted = number * target.Factor;
                        if (!double.IsFinite(converted)) return No($"{name}: \"{cell}\" is too large a number");
                        value = converted;
                        // A zero with a huge exponent has no last digit that a number holds: such a bound shows nothing.
                        half = Rounding(cell) * target.Factor is var last && double.IsFinite(last) ? last : 0;
                    }
                    cells[target.Key] = new(value is int whole ? whole : (double)value, half);
                }
                // A converted cell is the saved number when they differ by no more than the conversion rounds.
                values[target.Key] = Given(held, value, target.Factor != 1 ? half : 0);
            }

            var (computed, written, refused) = Evaluate(formulas, values, keyOf, sourceOf, codePageUnsure);
            if (computed == null) return (null, refused);
            foreach (int key in driven)
            {
                if (!values.TryGetValue(key, out var held) || reporting.Contains(key)) continue;
                long source = declarations[key].Id;
                object? value;
                if (held.StorageType == StorageType.String)
                {
                    if (!written.TryGetValue(source, out var text)) continue;
                    value = text;
                }
                else if (!computed.TryGetValue(source, out double number)) continue;
                else if (held.StorageType == StorageType.Double && !double.IsFinite(number)
                    || held.StorageType == StorageType.Integer && number is not (>= int.MinValue and <= int.MaxValue))
                    return No($"the formula of {declarations[key].Name} gives a number the parameter cannot hold");
                else if (held.StorageType == StorageType.Double) value = number;
                else if (held.StorageType == StorageType.Integer) value = (int)number;
                else if (held.StorageType == StorageType.ElementId)
                {
                    if (ElementId(number) is not long id || (id <= 0 ? (int)id : keyOf(id)) is not int element)
                        return No($"the formula of {declarations[key].Name} names no element of the file");
                    value = element;
                }
                else continue;
                // The formula gives the value; a cell that says otherwise for what shapes the family leaves open which Revit keeps.
                if (listed.Contains(key) && row.Cells[targets.FindIndex(target => target?.Key == key)].Length > 0
                    && !(cells.TryGetValue(key, out var cell) ? Math.Abs(Convert.ToDouble(value, CultureInfo.InvariantCulture) - cell.Number)
                            // A whole number has no rounding to allow for, so it is compared exactly.
                            <= cell.Tolerance + (cell.Tolerance == 0 ? 0 : 1e-9 * Math.Max(1, Math.Abs(cell.Number)))
                        : Equals(value, values[key].Value))
                    && Drives(key))
                    return (null, new("catalog-conflict", string.Create(CultureInfo.InvariantCulture,
                        $"the formula of {declarations[key].Name} gives {value} (internal units), not its cell \"{row.Cells[targets.FindIndex(target => target?.Key == key)]}\"")));
                // Reuse the stored number only if the same evaluation on the saved inputs gives the same result. A real change
                // can be very small, even when the inputs were converted to internal units before the evaluation.
                bool sameResult = value is double result && numbers.TryGetValue(source, out double baseline)
                    && BitConverter.DoubleToInt64Bits(result) == BitConverter.DoubleToInt64Bits(baseline);
                values[key] = Given(savedById[key], value, sameResult ? double.PositiveInfinity : 0);
            }
            // Any other measured value is that of the geometry of the type, which the file does not hold for a row. No formula reads
            // it: the saved one stood in for it above.
            foreach (int key in reporting.Except(measuredAsSaved).Union(unsure))
                if (values.TryGetValue(key, out var held)) values[key] = Given(held, null);
            return (new RvtFamilyType(row.Name, [.. saved.Parameters.Select(parameter => values[parameter.Id])]), null);
        }

        // Whether a formula reads the parameter or it may shape the family.
        bool Shapes(int key)
        {
            bool declared = declarations.TryGetValue(key, out var read);
            return declared && formulas.Reads(read!.Id) || !Remark(key) && (!declared || Drives(key));
        }

        // Only a converted cell or what a formula gives may reuse a saved number, and only where the two differ by the roundoff of
        // that calculation and the printed digits of a cell do not tell them apart: any other number is a value of its own.
        Parameter Given(Parameter held, object? value, double printed = 0)
        {
            if (Equals(value, held.Value)
                || value is double a && held.Value is double b && Math.Abs(a - b) <= Math.Min(printed, 1e-15 * Math.Abs(b)))
                return held;
            var copy = held.ShallowCopy(value);
            // The row gives the value, whether or not the saved type has one.
            copy.HasNoRevitValue = false;
            if (held.StorageType == StorageType.ElementId)
                copy.NativeElementId = value is int key && key > 0 && sourceOf(key) != key ? sourceOf(key) : null;
            return copy;
        }
    }

    // The digits of a whole number, with the blanks a cell may carry around them.
    private const NumberStyles WholeStyles = NumberStyles.AllowLeadingSign | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite;

    // Whether the cell is the stored value written out, for a value that has no unit.
    private static bool Repeats(string? cell, Parameter held, string? spec) => held.StorageType switch
    {
        StorageType.String => cell == held.Value as string,
        StorageType.Integer => held.Value is int whole && cell == whole.ToString(CultureInfo.InvariantCulture),
        StorageType.Double => spec != null && SpecNames(spec, "NUMBER") && held.Value is double real
            && cell == real.ToString(CultureInfo.InvariantCulture),
        _ => false,
    };

    private static bool Remark(int key) =>
        (BuiltInParameter)key is BuiltInParameter.ALL_MODEL_TYPE_COMMENTS or BuiltInParameter.ALL_MODEL_DESCRIPTION;

    private static long? ElementId(double number) =>
        number is >= int.MinValue and < FamilyFormulas.ElementIdUpperBound && double.IsInteger(number) ? (long)number : null;

    // Half of the last digit the number is written with.
    private static double Rounding(string cell)
    {
        var parts = cell.Trim().Split('e', 'E');
        int point = parts[0].IndexOf('.');
        int decimals = point < 0 ? 0 : parts[0].Length - point - 1;
        // Read as a number, so that an exponent past every whole number is not taken for none.
        double exponent = parts.Length > 1
            && double.TryParse(parts[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out double power) ? power : 0;
        return 0.5 * Math.Pow(10, exponent - decimals);
    }

    private static (Dictionary<long, double>? Numbers, Dictionary<long, string> Texts, RvtFamilyRefusal? Refusal) Evaluate(
        FamilyFormulas formulas, Dictionary<int, Parameter> values, Func<long, int?> keyOf, Func<int, long> sourceOf, bool asciiKeys)
    {
        var texts = new Dictionary<long, string>();
        Parameter? Of(long source) => (source < 0 ? source >= int.MinValue ? (int)source : null : keyOf(source)) is int key
            ? values.GetValueOrDefault(key) : null;
        var (numbers, refusal) = formulas.Evaluate(
            source => Of(source) switch
            {
                { StorageType: StorageType.Double, Value: double real } => real,
                { StorageType: StorageType.Integer, Value: int whole } => whole,
                _ => null,
            },
            text: source => Of(source) is { StorageType: StorageType.String } held ? held.Value as string ?? "" : null,
            writtenText: (id, text) => texts[id] = text, asciiKeys: asciiKeys,
            elementId: source => Of(source) is { StorageType: StorageType.ElementId, Value: int key }
                ? key > 0 ? sourceOf(key) : key : null);
        return (numbers, texts, refusal);
    }

    // What each column goes to, null for a column that goes to nothing that could shape the family; or why one is not understood.
    private static (List<Target?>? Targets, string? Error) Targets(Table table, RvtFamilyTypes types,
        Dictionary<int, FamilyFormulas.Row> declarations, Dictionary<int, Parameter> saved, IReadOnlyList<Element> elements,
        Func<int, bool> passed)
    {
        var targets = new List<Target?>();
        var seen = new HashSet<int>();
        static (List<Target?>?, string?) No(string why) => (null, why);
        foreach (var column in table.Columns)
        {
            var own = declarations.Where(pair => pair.Key > 0 && pair.Value.Name == column.Name).Select(pair => pair.Key).ToList();
            if (own.Count > 1) return No($"several parameters are named {column.Name}");
            int key;
            if (own.Count == 1) key = own[0];
            else if (Captions.TryGetValue(column.Name, out var builtIn)) key = (int)builtIn;
            else if (passed(targets.Count))
            {
                targets.Add(null);
                continue;
            }
            else return No($"no parameter is named {column.Name}");
            if (!seen.Add(key)) return No($"two columns give {column.Name}");
            // These say something of the type and shape nothing.
            bool remark = Remark(key) || (BuiltInParameter)key is BuiltInParameter.STRUCTURAL_SECTION_AREA;
            if (!saved.TryGetValue(key, out var held) || held.StorageType == StorageType.None)
            {
                if (!remark) return No($"the types store no value of a known kind for {column.Name}");
                targets.Add(null);
                continue;
            }
            bool other = column is { Spec: "OTHER" or "", Unit: "" };
            double factor = 1;
            ElementValues? named = null;
            if (held.StorageType == StorageType.Double)
            {
                string? spec = declarations.GetValueOrDefault(key)?.SpecType ?? held.SpecType
                    ?? ((BuiltInParameter)key is BuiltInParameter.FAMILY_ROUGH_WIDTH_PARAM or BuiltInParameter.FAMILY_ROUGH_HEIGHT_PARAM
                        ? "autodesk.spec.aec:length" : null);
                if (spec == null) return No($"what {column.Name} measures is not known");
                bool number = SpecNames(spec, "NUMBER");
                if (!(number && other) && !SpecNames(spec, column.Spec))
                    return No($"the column {column.Name} is a {column.Spec} and the parameter is not");
                if (column.Unit.Length > 0)
                {
                    if (Factor(column.Unit) is not double one) return No($"the unit {column.Unit} of {column.Name} is not known");
                    if (!Measures(column.Spec, column.Unit)) return No($"{column.Name} is a {column.Spec}, which is not measured in {column.Unit}");
                    factor = one;
                }
                else if (!number) return No($"the column {column.Name} has no unit");
            }
            else if (held.StorageType == StorageType.Integer)
            {
                if (!other && column.Spec != "NUMBER") return No($"the column {column.Name} is a {column.Spec} and the parameter a whole number");
                if (!other && column.Unit != "GENERAL") return No($"the whole-number column {column.Name} requires the GENERAL unit");
            }
            else if (!other) return No($"the column {column.Name} is a {column.Spec} and the parameter no measure");
            else if (held.StorageType == StorageType.ElementId)
            {
                named = Elements(key, types, elements, table.Rows.Select(row => row.Cells.ElementAtOrDefault(targets.Count)));
                if (named == null) return No($"what kind of element {column.Name} names is not known");
            }
            targets.Add(new(column, held, factor, named));
        }
        return (targets, null);
    }

    // The elements a column of elements may name: told by what the stored types give the parameter.
    private static ElementValues? Elements(int key, RvtFamilyTypes types, IReadOnlyList<Element> elements, IEnumerable<string?> cells)
    {
        var byId = new Dictionary<int, Element>();
        foreach (var element in elements)
            if (!element.IsBlockOnly) byId.TryAdd(element.Id, element);
        var stored = types.Types.Select(type => type.Parameters.FirstOrDefault(parameter => parameter.Id == key)?.Value is int id
            ? byId.GetValueOrDefault(id) : null).OfType<Element>().ToList();
        var categories = stored.Select(element => element.CategoryId).Distinct().ToList();
        if (categories.Contains((int)BuiltInCategory.OST_RasterImages)) return categories.Count == 1 ? new(null) : null;
        // A family type is written "Family : Type".
        if (stored.Any(element => element.SymbolFamilyId != null)
            || stored.Count == 0 && cells.Any(cell => cell is { Length: > 0 }) && cells.All(cell => cell is not { Length: > 0 } || cell.Contains(" : ")))
            return new(byId.Values.Where(element => element.SymbolFamilyId != null && element.Name != null
                    && (categories.Count == 0 || categories.Contains(element.CategoryId)))
                .Select(element => (Family: element.FamilyName ?? byId.GetValueOrDefault(element.SymbolFamilyId!.Value)?.Name, element))
                .Where(pair => pair.Family != null)
                .ToLookup(pair => pair.Family + " : " + pair.element.Name, pair => pair.element.Id, StringComparer.Ordinal));
        return categories is [var category]
            ? new(byId.Values.Where(element => element.CategoryId == category && element.Name != null)
                .ToLookup(element => element.Name!, element => element.Id, StringComparer.Ordinal))
            : null;
    }

    // Whether the type a column names is the specification: "HVAC_DUCT_SIZE" is autodesk.spec.aec.hvac:ductSize, "LENGTH" is
    // autodesk.spec.aec:length.
    internal static bool SpecNames(string spec, string column)
    {
        spec = UnitSchemaEvaluator.DisplayNameKey(spec);
        int colon = spec.LastIndexOf(':');
        if (colon < 0) return false;
        string name = spec[(colon + 1)..], scope = spec[..colon], written = column.Replace("_", "");
        const string Discipline = "autodesk.spec.aec.";
        return string.Equals(written, name, StringComparison.OrdinalIgnoreCase)
            || scope.StartsWith(Discipline, StringComparison.Ordinal)
                && string.Equals(written, scope[Discipline.Length..] + name, StringComparison.OrdinalIgnoreCase);
    }

    // Whether the unit is one of those Revit measures the type a column names in. Catalogues write a mass per metre without "MASS".
    internal static bool Measures(string type, string unit) => type == "NUMBER" && unit == "GENERAL"
        || type.FromSharedDataType().TryGetDisplayForParameterType(out var units)
            && units.Any(display => display.TryGetCatalogString(out string? name) && name.Replace("_MASS", "") == unit);

    /// <summary>The internal units (feet, kilograms, seconds, amperes) one of the unit a column names makes; null when not
    /// known.</summary>
    internal static double? Factor(string unit)
    {
        var words = unit.ToLowerInvariant().Split('_');
        string name = words[0] + string.Concat(words.Skip(1).Where(word => word.Length > 0)
            .Select(word => char.ToUpperInvariant(word[0]) + word[1..]));
        return ParameterMeasurement.InternalPerUnit("autodesk.unit.unit:" + name) ?? name switch
        {
            "watts" or "volts" => 1 / (MetresPerFoot * MetresPerFoot),
            "amperes" => 1,
            "pascals" => MetresPerFoot,
            "litersPerSecond" => 0.001 / (MetresPerFoot * MetresPerFoot * MetresPerFoot),
            _ => null,
        };
    }

    private static string Invariant(long number) => number.ToString(CultureInfo.InvariantCulture);
}
