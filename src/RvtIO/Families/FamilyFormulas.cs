using System.Globalization;
using OpenMcdf;
using RvtIO.Lookup;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Writing;
using static RvtIO.Writing.LoadedFamilyParameterWriter;

namespace RvtIO.Families;

/// <summary>The parameters of a family document with their formulas and size tables, read from its record, and the values they
/// give for the inputs of a type. Every calculation is Revit's or it is refused: an expression, a function or a table the
/// reader does not know gives a refusal, never a nearby value. Lengths are in feet, as the file stores them.</summary>
internal sealed class FamilyFormulas
{
    private const double Tolerance = 1e-9; // Revit's relative tolerance for comparing numbers
    private const double RevitPi = 3.14159265358979;
    private const string TableCount = "size-tables", TableName = "size-table-name", RowCount = "size-table-rows",
        ColumnCount = "size-table-columns", ColumnName = "size-table-column-name", ColumnUnit = "size-table-column-unit",
        RowCells = WideBlockWalker.AllItemsKeyPrefix + "size-table-row";
    private const string Arguments = WideBlockWalker.AllItemsKeyPrefix + "FunctionExpression.m_subexpressions";

    private enum Function : long
    {
        Sin = 1, Cos = 2, Tan = 3, Asin = 4, Acos = 5, Atan = 6, Exp = 7, Log = 8, Sqrt = 9, If = 10, Or = 11, And = 12,
        Not = 13, Abs = 14, Pi = 16, Round = 18, RoundUp = 19, RoundDown = 20, SizeLookup = 21, Ln = 22,
    }

    internal enum ColumnKind { Text, Number, Unsupported }

    /// <summary>A size table: its columns by name and its rows of numbers and texts, in the order of the file; a number is in
    /// feet, or whatever internal unit its column measures, and not a number where the unit is not known. The first column names
    /// the row; the lookup keys of a formula are matched against the columns after it.</summary>
    internal sealed record SizeTable(string Name, IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<object>> Rows)
    {
        internal IReadOnlyList<ColumnKind>? Kinds { get; init; }
        // Conversion can round distinct stored keys to the same internal value.
        internal IReadOnlyList<IReadOnlyList<object>>? StoredRows { get; init; }
    }

    internal sealed record Row(long Id, StorageType Storage, int? Formula, bool Reporting, Val Stored)
    {
        /// <summary>The parameter is one of the instance, whose value an instance keeps when its type changes.</summary>
        internal bool Instance { get; init; } = true;

        internal string? Name { get; init; }
        internal string? SpecType { get; init; }
        internal bool YesNo { get; init; }
    }

    internal readonly record struct Val(double Number = 0, string? Text = null)
    {
        internal long? ElementId { get; init; }

        internal static Val Reference(long id) => new(id) { ElementId = id };
    }

    internal const double ElementIdUpperBound = 9223372036854775808.0; // 2^63, exclusive

    private sealed class Refused(string code, string detail) : Exception
    {
        public RvtFamilyRefusal Refusal { get; } = new(code, detail);
    }

    // The expressions by the ones they are in, the parameters by their formulas (null where these are not read), and the expressions
    // that name a parameter.
    private sealed record Calculations(ILookup<int, int> Holders, ILookup<int, long>? Formulas, ILookup<long, int> References);

    private readonly WideBlockWalker _walker;
    private readonly WideBlockWalker.Walk _walk;
    private readonly Dictionary<long, Row> _rows;
    private ILookup<int, WideBlockWalker.Capture>? _slots;
    private Calculations? _calculations;

    internal FamilyFormulas(WideBlockWalker walker, WideBlockWalker.Walk walk, Dictionary<long, Row> rows, SizeTable[] tables)
    {
        (_walker, _walk, _rows, Tables) = (walker, walk, rows, tables);
    }

    /// <summary>The size tables of the document.</summary>
    internal IReadOnlyList<SizeTable> Tables { get; }

    /// <summary>Whether the document has the parameter.</summary>
    internal bool Defines(long id) => _rows.ContainsKey(id);

    /// <summary>The declarations of the family, even when a type omits a value for one of them.</summary>
    internal IReadOnlyDictionary<long, Row> Declarations => _rows;

    /// <summary>Whether <paramref name="id"/> is a parameter of the instance: unknown parameters count as such.</summary>
    internal bool IsInstance(long id) => !_rows.TryGetValue(id, out var row) || row.Instance;

    /// <summary>Whether the family holds a real number for <paramref name="id"/>: a length, an angle, a plain number.</summary>
    internal bool IsReal(long id) => _rows.TryGetValue(id, out var row) && row.Storage == StorageType.Double;

    /// <summary>Whether the family holds a whole number for <paramref name="id"/>: a yes/no, a count.</summary>
    internal bool IsWhole(long id) => _rows.TryGetValue(id, out var row) && row.Storage == StorageType.Integer;

    /// <summary>Whether the family holds a text for <paramref name="id"/>.</summary>
    internal bool IsText(long id) => _rows.TryGetValue(id, out var row) && row.Storage == StorageType.String;

    /// <summary>Whether a formula names <paramref name="id"/>, in whichever branch of it.</summary>
    internal bool Reads(long id) => _walk.Captures.Any(c => c.Key == "formula-reference" && c.Integer == id);

    /// <summary>The parameters the formula of <paramref name="id"/> names, in whichever branch and through the formulas of those.</summary>
    internal IReadOnlySet<long> ReadsOf(long id)
    {
        var reads = new HashSet<long>();
        var slots = _walk.Captures.ToLookup(c => c.QueueIndex);
        var seen = new HashSet<int>();
        var open = new Stack<int>();
        if (_rows.TryGetValue(id, out var row) && row.Formula is int first) open.Push(first);
        while (open.TryPop(out int slot))
        {
            if (!seen.Add(slot)) continue;
            foreach (var capture in slots[slot])
                if (capture.Key != "formula-reference")
                {
                    if (capture.QueuePosition > 0) open.Push(capture.QueuePosition);
                }
                else if (reads.Add(capture.Integer) && _rows.TryGetValue(capture.Integer, out var read) && read.Formula is int next) open.Push(next);
        }
        return reads;
    }

    /// <summary>The parameters formulas calculate from <paramref name="id"/>, in whichever branch and through others; null where a
    /// reference to one is in no formula of a parameter, as what it gives is then not known.</summary>
    internal IReadOnlySet<long>? CalculatedFrom(long id)
    {
        var (holders, formulas, references) = _calculations ??= ReadCalculations();
        if (formulas == null) return null;
        var calculated = new HashSet<long>();
        var open = new Stack<long>([id]);
        while (open.TryPop(out long read))
            foreach (int reference in references[read])
            {
                var above = new HashSet<int>();
                var slots = new Stack<int>([reference]);
                while (slots.TryPop(out int slot))
                    if (above.Add(slot))
                        foreach (int holder in holders[slot]) slots.Push(holder);
                var given = above.SelectMany(slot => formulas[slot]).ToList();
                if (given.Count == 0) return null;
                foreach (long parameter in given)
                    if (calculated.Add(parameter)) open.Push(parameter);
            }
        return calculated;
    }

    private Calculations ReadCalculations()
    {
        ILookup<int, long>? formulas = Array.Empty<(int Key, long Value)>().ToLookup(pair => pair.Key, pair => pair.Value);
        try
        {
            // Each type keeps a copy of the formulas beside those of the family. A record without any parameter store
            // captures none, and has no formula to read.
            if (_walk.Captures.Any(c => c.Key == "FamilyParams.m_params#"))
            {
                var stores = ReadStore(_walker, _walk, "FamilyBase.m_familyParams").Rows
                    .Concat(FamilyTypeTable.Read(_walker, _walk).Types.SelectMany(type => type.Values.Rows));
                formulas = stores.Where(row => row.Fields[1].Integer != 0)
                    .ToLookup(row => row.Fields[1].QueuePosition, row => row.Id);
            }
        }
        catch (RvtWriteRefusedException) { formulas = null; }
        return new(_walk.Captures.Where(c => c.QueuePosition > 0).ToLookup(c => c.QueuePosition, c => c.QueueIndex), formulas,
            _walk.Captures.Where(c => c.Key == "formula-reference").ToLookup(c => c.Integer, c => c.QueueIndex));
    }

    /// <summary>Whether a formula takes a parameter into more than sums, differences, products and quotients (see
    /// <see cref="FamilyLoadedFormulas.Bends"/>). The sine of a number is a number. What a whole-number parameter is given goes by
    /// steps, as it is rounded.</summary>
    internal bool Bends
    {
        get
        {
            // The expressions a parameter is in, from the ones that name it up.
            var holders = _walk.Captures.Where(c => c.QueuePosition > 0).ToLookup(c => c.QueuePosition, c => c.QueueIndex);
            var varying = new HashSet<int>();
            var open = new Stack<int>(_walk.Captures.Where(c => c.Key == "formula-reference").Select(c => c.QueueIndex));
            while (open.TryPop(out int slot))
                if (varying.Add(slot))
                    foreach (int holder in holders[slot]) open.Push(holder);
            return _rows.Values.Any(row => row.Storage == StorageType.Integer && row.Formula is int given && varying.Contains(given))
                || _walk.Captures.Any(c => varying.Contains(c.QueueIndex) && (c.Key == "FunctionExpression.m_function"
                || c.Key == "BinaryOperatorExpression.m_binaryOperator" && c.Integer is not (>= 1 and <= 4)));
        }
    }

    /// <summary>The parameters a formula gives the value of.</summary>
    internal IReadOnlySet<long> Driven => _rows.Values.Where(row => row.Formula != null).Select(row => row.Id).ToHashSet();

    /// <summary>The parameters whose value is measured from the geometry of the document: no formula calculates them, and
    /// another type has another value.</summary>
    internal IReadOnlySet<long> Reporting => _rows.Values.Where(row => row.Reporting).Select(row => row.Id).ToHashSet();

    /// <summary>The numbers the document stores for its parameters.</summary>
    internal IReadOnlyDictionary<long, double> Stored =>
        _rows.Values.Where(row => row.Storage is StorageType.Double or StorageType.Integer or StorageType.ElementId)
            .ToDictionary(row => row.Id, row => row.Stored.Number);

    /// <summary>The formulas and tables of the family <paramref name="ownerId"/> in the partitions of <paramref name="block"/>, or why
    /// they are not read.</summary>
    internal static (FamilyFormulas? Formulas, string? Error) Read(RootStorage root, long ownerId, ElementIdMap? ids,
        IReadOnlyDictionary<ulong, int>? currentCopies, int block)
    {
        try
        {
            var (walker, family, bodies) = FamilyRecordReader.WalkFamilyRecord(root, ownerId, currentCopies, block, CaptureKey);
            var store = ReadStore(walker, family, "FamilyBase.m_familyParams");
            var rows = new Dictionary<long, Row>();
            foreach (var named in store.Rows)
            {
                var parameter = FamilyRecordReader.Describe(walker, bodies, ids, named.Id);
                var storage = parameter.Storage;
                int? formula = named.Fields[1].Integer != 0 ? ParameterFormulaEvaluator.ChildSlot(named.Fields[1], family) : null;
                var stored = storage switch
                {
                    StorageType.Double => new Val(named.Fields[2].Real),
                    StorageType.Integer => new Val(named.Value(storage).Integer),
                    StorageType.ElementId => Val.Reference(named.Value(storage).Integer),
                    StorageType.String => new Val(Text: named.Fields[0].Text ?? ""),
                    _ => default,
                };
                if (!rows.TryAdd(named.Id, new(named.Id, storage, formula, named.Fields[7].Integer != 0, stored)
                    { Instance = named.Instance != 0, Name = parameter.Definition.Name, SpecType = parameter.Units?.SpecType,
                        YesNo = parameter.YesNo }))
                    throw ParameterWriter.Unverified($"The family stores parameter {named.Id} twice.");
            }
            return (new FamilyFormulas(walker, family, rows, ReadTables(family)), null);
        }
        catch (RvtWriteRefusedException ex) { return (null, ex.Message); }
    }

    /// <summary>The parameters of the family whose values a formula gives or the geometry measures (see <see cref="Driven"/> and
    /// <see cref="Reporting"/>), read without the size tables, which may use units that are not known. Throws
    /// <see cref="RvtWriteRefusedException"/> as <see cref="FamilyRecordReader.WalkFamilyRecord"/> does.</summary>
    internal static HashSet<long> ReadDriven(RootStorage root, long ownerId, IReadOnlyDictionary<ulong, int>? currentCopies, int block)
    {
        var (walker, family, _) = FamilyRecordReader.WalkFamilyRecord(root, ownerId, currentCopies, block, CaptureKey);
        return ReadStore(walker, family, "FamilyBase.m_familyParams").Rows
            .Where(named => named.Fields[1].Integer != 0 || named.Fields[7].Integer != 0).Select(named => named.Id).ToHashSet();
    }

    private static string? CaptureKey(SchemaClass declaring, SchemaField field) => (declaring.Name, field.Name) switch
    {
        ("FamilySizeTableManager", "m_mapSizeTables") => TableCount,
        ("std::pair< AString, FamilySizeTable >", "first") => TableName,
        ("FamilySizeTable", "m_cellValues") => RowCount,
        ("FamilySizeTable", "m_columns") => ColumnCount,
        ("FamilySizeTableColumn", "m_name") => ColumnName,
        ("ForgeTypeId", "m_typeId") => ColumnUnit,
        ("FamilySizeTableRow", "m_rowValues") => RowCells,
        ("DoubleParameterValue" or "IntegerParameterValue" or "StringParameterValue", "m_value") => declaring.Name + ".m_value",
        _ => StandaloneFamilyParameterWriter.CaptureKey(declaring, field),
    };

    internal static SizeTable[] ReadTables(WideBlockWalker.Walk walk)
    {
        if (walk.Captures.Where(c => c.Key == TableCount + "#").ToArray() is not [var count]) return [];
        // The fields by the object that holds them: searching the record for each cell of a large table takes hours.
        var slots = walk.Captures.ToLookup(c => c.QueueIndex);
        var items = slots[count.QueueIndex].ToArray();
        int at = Array.IndexOf(items, count) + 1;
        var tables = new List<SizeTable>();
        for (long t = 0; t < count.Integer; t++)
        {
            string name = Next(TableName).Text ?? throw Bad();
            var rowCount = Next(RowCount + "#");
            var rows = new List<IReadOnlyList<object>>();
            for (long r = 0; r < rowCount.Integer; r++)
            {
                long cells = Next(RowCells + "#").Integer;
                var row = new List<object>();
                for (long c = 0; c < cells; c++)
                {
                    int cell = ParameterFormulaEvaluator.ChildSlot(Next(RowCells + "@" + c), walk);
                    var values = slots[cell].Where(x => x.Key.EndsWith(".m_value", StringComparison.Ordinal)).ToArray();
                    row.Add(values is [var value] ? value.Key switch
                    {
                        "DoubleParameterValue.m_value" => value.Real,
                        "IntegerParameterValue.m_value" => (double)value.Integer,
                        "StringParameterValue.m_value" => value.Text ?? "",
                        _ => throw Bad(),
                    } : throw Bad());
                }
                rows.Add(row);
            }
            // Every column holds at least its name and two units: a count the rest of the record cannot hold is not read, and no
            // array is made from a number the file gives.
            int columnCount = Count(Next(ColumnCount + "#").Integer, (items.Length - at) / 3);
            var columns = new string[columnCount];
            var factors = new double[columnCount];
            var kinds = new ColumnKind[columnCount];
            for (int c = 0; c < columnCount; c++)
            {
                columns[c] = Next(ColumnName).Text ?? throw Bad();
                // The specification of the column, then its unit: a column of texts has neither.
                string spec = Next(ColumnUnit).Text ?? throw Bad();
                string unit = Next(ColumnUnit).Text ?? throw Bad();
                // A column in a unit that is not known has no numbers; a lookup that asks for one of them is refused.
                factors[c] = unit.Length == 0 ? 1 : ParameterMeasurement.InternalPerUnit(unit) ?? double.NaN;
                kinds[c] = spec.Length == 0 && unit.Length == 0 ? ColumnKind.Text
                    : double.IsNaN(factors[c]) ? ColumnKind.Unsupported : ColumnKind.Number;
            }
            if (rows.Any(row => row.Count != columns.Length)) throw Bad();
            bool convert = factors.Any(factor => factor != 1);
            IReadOnlyList<IReadOnlyList<object>> converted = convert
                ? [.. rows.Select(row => (IReadOnlyList<object>)[.. row.Select((cell, c) => cell is double number && factors[c] != 1
                    ? number * factors[c] : cell)])]
                : rows;
            tables.Add(new(name, columns, converted) { Kinds = kinds, StoredRows = convert ? rows : null });
        }
        return [.. tables];

        WideBlockWalker.Capture Next(string key) => at < items.Length && items[at].Key == key ? items[at++] : throw Bad();
        static RvtWriteRefusedException Bad() => ParameterWriter.Unverified("A size table of the family could not be read exactly.");
    }

    /// <summary>A count the file gives, when it is not negative and the record can hold that many items.</summary>
    internal static int Count(long count, long available) =>
        count >= 0 && count <= available ? (int)count : throw ParameterWriter.Unverified("A size table of the family could not be read exactly.");

    /// <summary>How deep the expressions of a formula may nest, parameters that give a value to one another included: a file
    /// made to nest deeper must not be able to use up the stack.</summary>
    internal const int MaxDepth = 200;

    /// <summary>Why a formula does not reproduce the value the document stores for its parameter; null when every one does.</summary>
    internal string? CheckStored()
    {
        var (values, refusal) = Evaluate(_ => null, skipMeasured: true);
        if (values == null) return $"{refusal!.Code}: {refusal.Detail}";
        foreach (var row in _rows.Values.Where(row => row.Formula != null && row.Storage is StorageType.Double or StorageType.Integer))
            if (!Close(values[row.Id], row.Stored.Number)) return $"parameter {row.Id} is {values[row.Id]:R}, stored {row.Stored.Number:R}";
        return null;
    }

    /// <summary>The number of every numeric parameter for the inputs of a type: <paramref name="input"/> gives the value of a
    /// parameter no formula calculates (null: the stored one) and <paramref name="text"/> that of a text parameter; the formulas
    /// are calculated from them. With <paramref name="givenOnly"/> the stored value of the document is never taken for a parameter
    /// that is given no value: it is refused, as the document may hold another type than the one the values are of. With
    /// <paramref name="writtenText"/> the text formulas are calculated too, and it is told the text of each once all of them and
    /// the numbers are. With <paramref name="asciiKeys"/> a text key outside ASCII that no row of its table has is refused instead
    /// of taking the default: the key may have been read in the wrong code page. <paramref name="elementId"/> supplies exact
    /// element references so a formula can refuse an ID that it cannot represent. With <paramref name="skipMeasured"/> a measured
    /// length or angle without a formula that is given no value and that no formula reads is left out. Or why it cannot be done.</summary>
    internal (Dictionary<long, double>? Values, RvtFamilyRefusal? Refusal) Evaluate(Func<long, double?> input, int maxDepth = MaxDepth,
        Func<long, string?>? text = null, bool givenOnly = false, Action<long, string>? writtenText = null,
        bool asciiKeys = false, Func<long, long?>? elementId = null, bool skipMeasured = false, Func<long, double?>? kept = null)
    {
        var memo = new Dictionary<long, Val>();
        var active = new HashSet<long>();
        int depth = 0;
        try
        {
            // A formula still needs checking when its row also has the reporting flag.
            foreach (var row in _rows.Values.Where(row => row.Storage is StorageType.Double or StorageType.Integer or StorageType.ElementId))
                if (!skipMeasured || !row.Reporting || row.Formula != null || row.Storage != StorageType.Double || input(row.Id) != null)
                    Parameter(row.Id);
            // A caller that asks for no texts is not refused for a text formula that no number is calculated from.
            if (writtenText != null)
                foreach (var (id, written) in _rows.Values.Where(row => row.Storage == StorageType.String && row.Formula != null)
                    .Select(row => (row.Id, Parameter(row.Id).Text!)).ToList())
                    writtenText(id, written);
            return (_rows.Values.Where(row => memo.ContainsKey(row.Id) && row.Storage is StorageType.Double or StorageType.Integer or StorageType.ElementId)
                .ToDictionary(row => row.Id, row => memo[row.Id].Number), null);
        }
        catch (Refused refused) { return (null, refused.Refusal); }
        catch (RvtWriteRefusedException ex) { return (null, new("unsupported-construct", ex.Message)); }

        Val Parameter(long id)
        {
            if (memo.TryGetValue(id, out var known)) return known;
            if (!_rows.TryGetValue(id, out var row)) throw new Refused("unrecognized-reference", "formula parameter " + Text(id));
            if (!active.Add(id)) throw new Refused("unsupported-construct", "formulas of parameter " + Text(id) + " depend on each other");
            Val value;
            if (kept?.Invoke(id) is double stale) value = new(stale);
            else if (row.Formula is int slot)
            {
                value = Visit(slot);
                if (value.Text != null != (row.Storage == StorageType.String))
                    throw Unsupported($"the parameter {Text(id)} is given a {(value.Text != null ? "text" : "number")} by its formula");
                // Revit rounds the number of a whole-number parameter, a half up, as the values it stored for such formulas show. None
                // of them shows where it takes a half below zero.
                if (row.Storage == StorageType.Integer)
                    value = value.Number < 0 && value.Number - Math.Floor(value.Number) == 0.5
                        ? throw Unsupported($"the whole-number parameter {Text(id)} is given a half below zero by its formula")
                        : new(ParameterFormulaEvaluator.Round(value.Number));
            }
            else if (text?.Invoke(id) is string givenText)
                value = row.Storage == StorageType.String ? new(Text: givenText) : throw Unsupported("a text where a number is");
            else if (row.Storage == StorageType.ElementId && elementId?.Invoke(id) is long sourceId)
                value = Val.Reference(sourceId);
            else if (input(id) is double given)
                value = row.Storage != StorageType.String ? new(given) : throw Unsupported("a number where a text is");
            else if (row.Reporting) throw new Refused("underdetermined", "measured parameter " + Text(id));
            else if (givenOnly) throw new Refused("underdetermined", "parameter " + Text(id) + " is given no value");
            else value = row.Stored;
            active.Remove(id);
            memo[id] = value;
            return value;
        }

        Val Visit(int slot)
        {
            if (++depth > maxDepth) throw Unsupported("formulas nested deeper than " + Text(maxDepth));
            try
            {
                var value = Evaluated(slot);
                // An overflow can become finite again, for example when used as a divisor.
                if (value.Text == null && !double.IsFinite(value.Number)) throw Unsupported("a non-finite number in a formula");
                return value;
            }
            finally { depth--; }
        }

        Val Evaluated(int slot)
        {
            switch (_walker.Class(_walk.Queue[slot])?.Name)
            {
                case "ParameterExpression":
                    var referenced = Parameter(Field(slot, "formula-reference").Integer);
                    if (referenced.ElementId is long id && (referenced.Number >= ElementIdUpperBound || (long)referenced.Number != id))
                        throw Unsupported($"element ID {Text(id)} cannot be represented exactly in a formula");
                    return referenced;
                case "NumberConstantExpression": return new(Field(slot, "NumberConstantExpression.m_value").Real);
                case "StringConstantExpression": return new(Text: Field(slot, "StringConstantExpression.m_value").Text ?? "");
                case "ParenExpression": return Visit(Child(slot, "ParenExpression.m_pSubexpression"));
                case "UnaryOperatorExpression":
                    if (Field(slot, "UnaryOperatorExpression.m_unaryOperator").Integer != 1) throw Unsupported("unary operator");
                    return new(-Number(Visit(Child(slot, "UnaryOperatorExpression.m_pSubexpression"))));
                case "BinaryOperatorExpression":
                    long operation = Field(slot, "BinaryOperatorExpression.m_binaryOperator").Integer;
                    double left = Number(Visit(Child(slot, "BinaryOperatorExpression.m_pLeftSubexpression")));
                    double right = Number(Visit(Child(slot, "BinaryOperatorExpression.m_pRightSubexpression")));
                    return operation switch
                    {
                        1 => new(left + right),
                        2 => new(left - right),
                        3 => new(left * right),
                        4 when Math.Abs(right) > Tolerance => new(left / right),
                        5 when Math.Pow(left, right) is double power && double.IsFinite(power) => new(power),
                        6 => Truth(Compare(left, right) == 0),
                        7 => Truth(Compare(left, right) > 0),
                        8 => Truth(Compare(left, right) < 0),
                        _ => throw Unsupported("binary operator " + Text(operation)),
                    };
                case "FunctionExpression": return Call(slot);
                default: throw Unsupported(_walker.Class(_walk.Queue[slot])?.Name ?? "an expression");
            }
        }

        Val Call(int slot)
        {
            var function = (Function)Field(slot, "FunctionExpression.m_function").Integer;
            long given = Field(slot, Arguments + "#").Integer;
            int count = given is >= 0 and <= 1024 ? (int)given : throw Unsupported("number of arguments " + Text(given));
            Val Argument(int index) => Visit(Child(slot, Arguments + "@" + index));
            if (function == Function.SizeLookup) return Lookup(count, Argument);
            if (function == Function.Pi && count == 0) return new(RevitPi);
            switch (function, count)
            {
                case (Function.If, 3): return Argument(Flag(Argument(0)) ? 1 : 2);
                case (Function.And, >= 2): return Truth(Enumerable.Range(0, count).All(index => Flag(Argument(index))));
                case (Function.Or, >= 2): return Truth(Enumerable.Range(0, count).Any(index => Flag(Argument(index))));
                case (Function.Not, 1): return Truth(!Flag(Argument(0)));
            }
            double x = count == 1 ? Number(Argument(0)) : throw Unsupported("function " + Text((long)function));
            return function switch
            {
                Function.Abs => new(Math.Abs(x)),
                Function.Sqrt when x >= 0 => new(Math.Sqrt(x)),
                Function.Exp when Math.Exp(x) is double e && Math.Abs(e) <= 1e30 => new(e),
                Function.Log when x >= Tolerance => new(Math.Log10(x)),
                Function.Ln when x >= Tolerance => new(Math.Log(x)),
                Function.Sin => new(Math.Sin(x)),
                Function.Cos => new(Math.Cos(x)),
                Function.Tan when Math.Abs(Math.Cos(x)) > Tolerance => new(Math.Tan(x)),
                Function.Asin when Math.Abs(x) <= 1 => new(Math.Asin(x)),
                Function.Acos when Math.Abs(x) <= 1 => new(Math.Acos(x)),
                Function.Atan => new(Math.Atan(x)),
                Function.Round => new(ParameterFormulaEvaluator.Round(x)),
                Function.RoundUp => new(Math.Ceiling(x)),
                Function.RoundDown => new(Math.Floor(x)),
                _ => throw Unsupported("argument of function " + Text((long)function)),
            };
        }

        // size_lookup(table, column, default, key...): the value of the column in the row whose columns after the first are the keys.
        Val Lookup(int count, Func<int, Val> argument)
        {
            if (count < 4 || argument(0).Text is not { } tableName || argument(1).Text is not { } columnName)
                throw Unsupported("size_lookup arguments");
            var table = Tables.SingleOrDefault(candidate => candidate.Name == tableName)
                ?? throw new Refused("unrecognized-reference", "size table " + tableName);
            int column = IndexOf(table.Columns, columnName);
            Val[] keys = [.. Enumerable.Range(3, count - 3).Select(index => argument(index))];
            // A non-finite number of the table is no size that a key can be close to, so the table is not read.
            if (table.Rows.Any(row => row.Skip(1).Take(keys.Length).Any(cell => cell is double number && !double.IsFinite(number))))
                throw Unsupported("size_lookup non-finite table key");
            if (keys.Length >= table.Columns.Count) throw Unsupported("size_lookup keys");
            // Only a row that has every key is the row.
            var rows = RowsOf(table, keys, column) ?? throw Unsupported("size_lookup text of another case");
            string Keys() => string.Join(", ", keys.Select(key => key.Text ?? key.Number.ToString("R", CultureInfo.InvariantCulture)));
            // No row is the default the formula gives for that case (the third argument), as the Revit documentation says.
            if (rows is { Count: 0 })
            {
                if (!KeysFit(table, keys)) throw Unsupported("size_lookup keys of another kind than their columns");
                if (asciiKeys && keys.Any(key => key.Text?.Any(letter => letter > '\x7F') == true))
                    throw Unsupported("size_lookup key of an 8-bit text that no row has");
                // The tolerance is relative, so rounding takes a key of zero off its row: the default is not the answer there.
                if (HasNear(table, keys)) throw Unsupported("size_lookup keys within rounding of a row");
                return argument(2);
            }
            // RowsOf keeps the first row per exact stored key. Distinct near keys are not ordered against one another.
            var chosen = rows[0];
            if (rows.Any(row => !Equals(row[column], chosen[column])))
                throw new Refused("underdetermined", $"row of {tableName} for {Keys()}");
            return chosen[column] switch
            {
                double result => double.IsNaN(result) ? throw Unsupported("size table column " + columnName + " in a unit that is not known")
                    : new(result),
                // An empty cell of a column of numbers is not a text, even where all of them are empty: only a column of texts
                // gives one, and only where it holds nothing else.
                string written when table.Kinds?[column] == ColumnKind.Text && table.Rows.All(row => row[column] is string) => new(Text: written),
                _ => throw new Refused("underdetermined", $"row of {tableName} for {Keys()}"),
            };
        }

        int Child(int parent, string key) => ParameterFormulaEvaluator.ChildSlot(FieldOf(parent, key), _walk);

        WideBlockWalker.Capture Field(int slot, string key) => FieldOf(slot, key);

        WideBlockWalker.Capture FieldOf(int slot, string key) =>
            (_slots ??= _walk.Captures.ToLookup(c => c.QueueIndex))[slot].Where(c => c.Key == key).ToArray() is [var field] ? field
                : throw Unsupported("expression field " + key);
    }

    /// <summary>Whether no row can be missed for a reason other than the keys: every cell of a key's column is of the kind the key is
    /// (a text, or a number in a unit that is known), so that a key no row has is a size the table has none of and the default is
    /// the answer. An empty cell of a number column is a row without that number: no key but a zero is it, whatever it is read
    /// as.</summary>
    internal static bool KeysFit(SizeTable table, IReadOnlyList<Val> keys)
    {
        if (!MatchColumnKinds(table, keys)) return false;
        // A blank cell is no row only in a column whose kind is known to be numbers: a blank beside text or an unknown unit is not.
        var numeric = keys.Select((_, index) => NumericColumn(table, index + 1)).ToArray();
        return table.Rows.All(row => keys.Select((key, index) => key.Text != null ? row[index + 1] is string
            : row[index + 1] is double number && !double.IsNaN(number)
                || row[index + 1] is "" && Math.Abs(key.Number) > Tolerance && numeric[index]).All(fits => fits));
    }

    private static bool MatchColumnKinds(SizeTable table, IReadOnlyList<Val> keys)
    {
        if (keys.Count >= table.Columns.Count) return false;
        if (table.Kinds is not { } kinds) return true;
        for (int i = 0; i < keys.Count; i++)
            if (kinds[i + 1] != (keys[i].Text == null ? ColumnKind.Number : ColumnKind.Text)) return false;
        return true;
    }

    // Decoded columns use their declaration, including when every cell is blank. Tables without declarations must have a
    // known numeric cell to establish that a blank is not text.
    private static bool NumericColumn(SizeTable table, int column)
    {
        if (table.Kinds is { } kinds) return kinds[column] == ColumnKind.Number;
        var cells = table.Rows.Select(row => row[column]).Where(cell => cell is not "").ToArray();
        return cells.Length > 0 && cells.All(cell => cell is double number && !double.IsNaN(number));
    }

    /// <summary>Whether a row of <paramref name="table"/> has the <paramref name="keys"/> but for a rounding of its numbers that the
    /// relative tolerance does not cover, as that of a zero.</summary>
    internal static bool HasNear(SizeTable table, IReadOnlyList<Val> keys) =>
        MatchColumnKinds(table, keys) && table.Rows.Any(row => keys.Select((key, index) => key.Text != null ? row[index + 1] is string cell && cell == key.Text
            : row[index + 1] is double number && (Close(number, key.Number) || Math.Abs(number - key.Number) <= Tolerance)).All(match => match));

    /// <summary>The rows of <paramref name="table"/> whose columns after the first are <paramref name="keys"/>, in order: a text key
    /// is the same text, a number key a number that is close. For a lookup of <paramref name="column"/>, only the first row of
    /// each exact stored tuple is eligible. Null when ignoring text case admits other eligible rows, unless there is an exact
    /// match and all eligible rows give the same value for that column.</summary>
    internal static IReadOnlyList<IReadOnlyList<object>>? RowsOf(SizeTable table, IReadOnlyList<Val> keys, int column = -1)
    {
        if (!MatchColumnKinds(table, keys)) return [];
        bool Has(IReadOnlyList<object> row, StringComparison comparison) => keys.Select((key, index) => key.Text != null
            ? row[index + 1] is string cell && string.Equals(cell, key.Text, comparison)
            : row[index + 1] is double number && Close(number, key.Number)).All(match => match);
        var rows = new List<IReadOnlyList<object>>();
        var otherCase = new List<IReadOnlyList<object>>();
        var stored = table.StoredRows ?? table.Rows;
        var seen = column < 0 ? null : new HashSet<IReadOnlyList<object>>(EqualityComparer<IReadOnlyList<object>>.Create(SameKeys, KeyHash));
        for (int i = 0; i < table.Rows.Count; i++)
        {
            var row = table.Rows[i];
            bool exact = Has(row, StringComparison.Ordinal);
            if (!exact && !Has(row, StringComparison.OrdinalIgnoreCase)) continue;
            // Exact stored duplicates have identical match eligibility in both comparisons.
            if (seen != null && !seen.Add(stored[i])) continue;
            (exact ? rows : otherCase).Add(row);
        }
        return otherCase.Count == 0 || column >= 0 && rows.Count > 0
            && rows.Concat(otherCase).All(row => Equals(row[column], rows[0][column])) ? rows : null;

        bool SameKeys(IReadOnlyList<object>? left, IReadOnlyList<object>? right)
        {
            if (left == null || right == null) return left == right;
            for (int i = 1; i <= keys.Count; i++)
                if (!Equals(left[i], right[i])) return false;
            return true;
        }

        int KeyHash(IReadOnlyList<object> row)
        {
            var hash = new HashCode();
            for (int i = 1; i <= keys.Count; i++) hash.Add(row[i]);
            return hash.ToHashCode();
        }
    }

    private static int IndexOf(IReadOnlyList<string> columns, string name)
    {
        for (int i = 0; i < columns.Count; i++)
            if (columns[i] == name) return i;
        throw new Refused("unrecognized-reference", "size table column " + name);
    }

    private static double Number(Val value) =>
        value.Text == null ? value.Number : throw Unsupported("a text where a number is");

    private static bool Flag(Val value) => value.Text == null ? value.Number != 0 : throw Unsupported("a text where a condition is");

    /// <summary>A yes or a no, as a yes/no parameter holds it.</summary>
    private static Val Truth(bool holds) => new(holds ? 1 : 0);

    // The magnitudes are scaled one by one only where their sum overflows, so that small numbers are compared as they are.
    // Never close to a number that is not finite.
    private static bool Close(double a, double b) => double.IsFinite(a) && double.IsFinite(b)
        && Math.Abs(a - b) <= (Math.Abs(a) + Math.Abs(b) is var sum && double.IsFinite(sum)
            ? Tolerance * sum : Tolerance * Math.Abs(a) + Tolerance * Math.Abs(b));

    // Two numbers that differ by no more than Revit's tolerance are not told apart the way it does: that is not established.
    private static int Compare(double a, double b)
    {
        if (a == b) return 0;
        if (Close(a, b)) throw Unsupported("a comparison within Revit's tolerance");
        return a < b ? -1 : 1;
    }

    private static string Text(long number) => number.ToString(CultureInfo.InvariantCulture);

    private static Refused Unsupported(string what) => new("unsupported-construct", what);
}
