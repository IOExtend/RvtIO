using System.Globalization;
using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;

namespace RvtIO.Parsing;

internal static partial class ElementBuilder
{
    internal static TfBlockDeserializer.ScheduleTableDef ResolveRevisionTextTypes(ParsingState state,
        TfBlockDeserializer.ScheduleTableDef table)
    {
        if (table.CategoryId != (int)BuiltInCategory.OST_Revisions
            || CapHeight(table.TextTypeIds.Header) is not double header
            || CapHeight(table.TextTypeIds.Body) is not double body) return table;
        return table with { RevisionCapHeightsFt = (header, body) };

        double? CapHeight(int id)
        {
            if (id <= 0 || !state.NativeParams.TryGetValue((uint)id, out var type)
                || type.Fields.GetValueOrDefault("625:m_bBold") != 0
                || type.Fields.GetValueOrDefault("625:m_bItalic") != 0
                || type.Fields.GetValueOrDefault("625:m_fontId") is not (> 0 and var fontId)
                || !state.NativeParams.TryGetValue((uint)fontId, out var font)
                || !string.Equals(font.StringFields.GetValueOrDefault("1923:m_name"), "Arial", StringComparison.OrdinalIgnoreCase))
                return null;
            double height = font.DoubleFields.GetValueOrDefault("1923:m_size");
            return height is > 0 and < 1 ? height : null;
        }
    }

    internal static Dictionary<int, List<List<RevitFileInfo.ScheduleCellValue>>> EvaluateScheduleRows(RevitFileInfo info, ParsingState state)
    {
        var result = new Dictionary<int, List<List<RevitFileInfo.ScheduleCellValue>>>();
        foreach (var (id, entry) in state.ScheduleTables)
        {
            if (entry is not { BlockCount: 1, Table: { } table }
                || BuildScheduleRows(table, info.Elements, state) is not { } rows) continue;
            result.Add((int)id, rows);
        }
        return result;
    }

    internal static List<List<RevitFileInfo.ScheduleCellValue>>? BuildScheduleRows(TfBlockDeserializer.ScheduleTableDef table,
        IEnumerable<Element> elements, ParsingState state)
    {
        const int stringKind = 606, integerKind = 2756, yesNoKind = 2866;
        const int beginsWith = 10;
        if (table.RowBindings is not { Itemized: true, Unsupported: false } binding
            || table.BodySections is not [{ } section] || binding.FieldIds.Count != binding.FieldObjects.Count)
            return null;

        var fields = new Dictionary<int, (int Parameter, bool Hidden, int Source, int Kind)>();
        for (int i = 0; i < binding.FieldIds.Count; i++)
        {
            if (!binding.Fields.TryGetValue(binding.FieldObjects[i], out var field)) return null;
            int kind;
            if (field is { Parameter: > 0, Source: 0 }
                && state.NativeParams.TryGetValue((uint)field.Parameter, out var definition)
                && definition.Fields.TryGetValue("2870:m_pParamDef.class", out int definedKind)
                && definedKind is stringKind or integerKind or yesNoKind)
                kind = definedKind;
            else if (field is { Source: 0, Parameter: (int)BuiltInParameter.ALL_MODEL_MARK or (int)BuiltInParameter.ELEM_FAMILY_AND_TYPE_PARAM }
                or { Source: 1, Parameter: (int)BuiltInParameter.ALL_MODEL_MANUFACTURER or (int)BuiltInParameter.ALL_MODEL_MODEL })
                kind = stringKind;
            else
                return null;
            if (!fields.TryAdd(binding.FieldIds[i], (field.Parameter, field.Hidden, field.Source, kind))) return null;
        }

        var columns = binding.FieldIds.Where(id => !fields[id].Hidden).ToArray();
        if (columns.Length != table.Columns.Count) return null;
        var filters = new List<TfBlockDeserializer.ScheduleFilterBinding>();
        foreach (int index in binding.FilterObjects)
        {
            if (!binding.Filters.TryGetValue(index, out var filter) || !fields.TryGetValue(filter.Field, out var field))
                return null;
            bool valid = field.Kind == stringKind
                ? filter is { Type: beginsWith, Storage: 3, Text.Length: > 0 }
                : filter is { Type: 2 or 3, Storage: 1 };
            if (!valid) return null;
            filters.Add(filter);
        }

        var sorts = new List<(int Field, int Kind, int Order)>();
        foreach (int index in binding.SortObjects)
        {
            if (!binding.Sorts.TryGetValue(index, out var sort) || sort is not { GroupFlags: 0, Order: 0 or 1 }
                || !fields.TryGetValue(sort.Field, out var field)) return null;
            sorts.Add((sort.Field, field.Kind, sort.Order));
        }

        var all = elements as IReadOnlyList<Element> ?? elements.ToArray();
        var types = fields.Values.Any(field => field.Source == 1 || field.Parameter == (int)BuiltInParameter.ELEM_FAMILY_AND_TYPE_PARAM)
            ? all.Where(element => element.RootClassName == "FamilySymbol").ToDictionary(element => element.Id)
            : null;
        bool hasCustomFields = fields.Values.Any(field => field.Parameter > 0);
        var items = new List<(int Id, Dictionary<int, (string? Text, int Integer)> Values)>();
        foreach (var element in all)
        {
            if (element.CategoryId != table.CategoryId || element.RootClassName != "FamilyInstance") continue;
            var native = state.NativeParams.GetValueOrDefault((uint)element.Id);
            if (hasCustomFields && native is not { TailWalkComplete: true }) continue;
            Dictionary<int, TfBlockDeserializer.NamedParamRecord>? named = null;
            if (hasCustomFields)
            {
                named = new();
                foreach (var parameter in native!.NamedParams)
                    named.TryAdd(parameter.ParamId, parameter);
            }

            var values = new Dictionary<int, (string? Text, int Integer)>();
            foreach (var (id, field) in fields)
            {
                if (field.Parameter > 0)
                {
                    if (named!.TryGetValue(field.Parameter, out var value))
                        values.Add(id, (value.Str, value.Int));
                }
                else if (field.Source == 1)
                {
                    if (types?.GetValueOrDefault(element.TypeId) is { } type)
                        values.Add(id, (type.LookupParameter((BuiltInParameter)field.Parameter)?.Value as string ?? "", 0));
                }
                else if (field.Parameter == (int)BuiltInParameter.ELEM_FAMILY_AND_TYPE_PARAM)
                {
                    if (element.FamilyName is { Length: > 0 } family && types?.GetValueOrDefault(element.TypeId)?.Name is { Length: > 0 } type)
                        values.Add(id, ($"{family}: {type}", 0));
                }
                else if (element.LookupParameter((BuiltInParameter)field.Parameter)?.Value is string text)
                    values.Add(id, (text, 0));
            }
            if (!filters.All(filter => values.TryGetValue(filter.Field, out var value)
                && (filter.Type switch
                {
                    beginsWith => value.Text?.StartsWith(filter.Text!, StringComparison.Ordinal) == true,
                    2 => value.Integer == filter.Value,
                    _ => value.Integer != filter.Value,
                }))) continue;
            if (columns.Any(c => !values.ContainsKey(c)) || sorts.Any(s => !values.ContainsKey(s.Field))) continue;
            items.Add((element.Id, values));
        }

        int spacer = binding.InitialSpacer ? 1 : 0;
        if (items.Count == 0 || items.Count + spacer != section.BodyRows) return null;
        items.Sort((left, right) =>
        {
            foreach (var sort in sorts)
            {
                var a = left.Values[sort.Field];
                var b = right.Values[sort.Field];
                int order = sort.Kind == stringKind ? string.CompareOrdinal(a.Text, b.Text) : a.Integer.CompareTo(b.Integer);
                if (order != 0) return sort.Order == 0 ? order : -order;
            }
            return left.Id.CompareTo(right.Id);
        });

        var rows = new List<List<RevitFileInfo.ScheduleCellValue>>();
        if (spacer > 0) rows.Add(Enumerable.Repeat(new RevitFileInfo.ScheduleCellValue(""), columns.Length).ToList());
        foreach (var item in items)
            rows.Add(columns.Select(column =>
            {
                var value = item.Values[column];
                return fields[column].Kind switch
                {
                    stringKind => new RevitFileInfo.ScheduleCellValue(value.Text ?? ""),
                    yesNoKind => new RevitFileInfo.ScheduleCellValue("", value.Integer != 0),
                    _ => new RevitFileInfo.ScheduleCellValue(value.Integer.ToString(CultureInfo.InvariantCulture)),
                };
            }).ToList());
        return rows;
    }
}
