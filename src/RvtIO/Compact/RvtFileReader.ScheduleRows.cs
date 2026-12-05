using RvtIO.BuiltIns;
using RvtIO.Compact;
using RvtIO.Model;
using RvtIO.Parsing;

namespace RvtIO;

public partial class RvtFileReader
{
    static partial void EvaluateBuiltInScheduleRows(RevitFileInfo info)
    {
        if (info.ScheduleTables == null || info.SerializedFormatSettings is not { } formatting) return;
        Dictionary<int, List<List<RevitFileInfo.ScheduleCellValue>>>? resolved = null;
        foreach (var (id, table) in info.ScheduleTables)
        {
            if (info.EvaluatedScheduleRows?.ContainsKey(id) == true) continue;
            if (BuildStructuralColumnScheduleRows(info, id, table, formatting) is { } rows)
            {
                resolved ??= info.EvaluatedScheduleRows as Dictionary<int, List<List<RevitFileInfo.ScheduleCellValue>>>
                    ?? (info.EvaluatedScheduleRows != null ? new(info.EvaluatedScheduleRows) : new());
                resolved[id] = rows;
            }
        }
        if (resolved != null) info.EvaluatedScheduleRows = resolved;
    }

    internal static List<List<RevitFileInfo.ScheduleCellValue>>? BuildStructuralColumnScheduleRows(RevitFileInfo info,
        int scheduleId, TfBlockDeserializer.ScheduleTableDef table, CompactFormatSettings formatting)
    {
        if (table.CategoryId != (int)BuiltInCategory.OST_StructuralColumns
            || table.RowBindings is not { Itemized: true, Unsupported: false, SortObjects.Count: 0, FilterObjects.Count: 0 } binding
            || table.BodySections is not [{ } section] || binding.FieldIds.Count != binding.FieldObjects.Count
            || binding.FieldIds.Distinct().Count() != binding.FieldIds.Count) return null;

        var fields = new List<BuiltInParameter>();
        foreach (int index in binding.FieldObjects)
        {
            if (!binding.Fields.TryGetValue(index, out var field) || field.Source != 0 || field.Hidden
                || (BuiltInParameter)field.Parameter is not (BuiltInParameter.ELEM_FAMILY_PARAM
                    or BuiltInParameter.ELEM_TYPE_PARAM or BuiltInParameter.INSTANCE_LENGTH_PARAM
                    or BuiltInParameter.SCHEDULE_BASE_LEVEL_PARAM or BuiltInParameter.SCHEDULE_TOP_LEVEL_PARAM
                    or BuiltInParameter.SCHEDULE_BASE_LEVEL_OFFSET_PARAM or BuiltInParameter.SCHEDULE_TOP_LEVEL_OFFSET_PARAM))
                return null;
            fields.Add((BuiltInParameter)field.Parameter);
        }
        if (fields.Count == 0 || fields.Count != table.Columns.Count) return null;

        var hidden = ViewPhaseVisibility.HiddenInView(info, scheduleId);
        var elements = info.Elements.Where(element => element.CategoryId == table.CategoryId
            && element.RootClassName == "FamilyInstance" && hidden?.Contains(element.Id) != true)
            .OrderBy(element => element.Id).ToArray();
        int spacer = binding.InitialSpacer ? 1 : 0;
        if (elements.Length == 0 || elements.Length + spacer != section.BodyRows) return null;

        var byId = new Dictionary<int, Element>();
        foreach (var element in info.Elements) byId.TryAdd(element.Id, element);
        var rows = new List<List<RevitFileInfo.ScheduleCellValue>>(section.BodyRows);
        if (spacer > 0) rows.Add(Enumerable.Repeat(new RevitFileInfo.ScheduleCellValue(""), fields.Count).ToList());
        foreach (var element in elements)
        {
            var row = new List<RevitFileInfo.ScheduleCellValue>(fields.Count);
            foreach (var field in fields)
            {
                if (element.LookupParameter(field)?.Value is not { } value) return null;
                string? text = (field, value) switch
                {
                    (BuiltInParameter.ELEM_FAMILY_PARAM, int type) => byId.GetValueOrDefault(type)?.FamilyName,
                    (BuiltInParameter.ELEM_TYPE_PARAM, int type) => byId.GetValueOrDefault(type)?.Name,
                    (BuiltInParameter.SCHEDULE_BASE_LEVEL_PARAM or BuiltInParameter.SCHEDULE_TOP_LEVEL_PARAM, int level)
                        => byId.GetValueOrDefault(level)?.Name,
                    (BuiltInParameter.INSTANCE_LENGTH_PARAM or BuiltInParameter.SCHEDULE_BASE_LEVEL_OFFSET_PARAM
                        or BuiltInParameter.SCHEDULE_TOP_LEVEL_OFFSET_PARAM, double length) when double.IsFinite(length)
                        => CompactValueFormatter.Format(length, ProjectLengthUnits.LengthSpecName, formatting),
                    _ => null,
                };
                if (text == null) return null;
                row.Add(new(text));
            }
            rows.Add(row);
        }
        return rows;
    }
}
