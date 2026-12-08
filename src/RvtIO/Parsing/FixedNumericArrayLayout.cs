namespace RvtIO.Parsing;

// Counted arrays of inline, fixed-width numbers carry neither class tags nor element IDs.
// Compare the stored layout before preserving an array without walking its items.
internal static class FixedNumericArrayLayout
{
    internal const uint IteratedItemLimit = 5_000_000;

    internal static int CompatibleItemWidth(
        IReadOnlyDictionary<int, SchemaClass> source, SchemaField field,
        IReadOnlyDictionary<int, SchemaClass> target, SchemaField targetField)
    {
        if (field.Name != targetField.Name || field.Extra != targetField.Extra ||
            field is not { Type: 14, Mods: 0x50, Ref: int sourceId, Ref2: null, Args: null } ||
            targetField is not { Type: 14, Mods: 0x50, Ref: int targetId, Ref2: null, Args: null })
            return 0;

        var widths = new Dictionary<(int, int), int>();
        return ClassWidth(sourceId, targetId, 0);

        int ClassWidth(int leftId, int rightId, int depth)
        {
            if (depth >= 40) return 0;
            if (!widths.TryAdd((leftId, rightId), 0)) return widths[(leftId, rightId)];
            // An ElementId item reduces to a number when both releases store 4-byte ids, but it is still an element id:
            // the transcoder must clear or log each one, so such an array is not copied as numbers.
            if (!source.TryGetValue(leftId, out var before) || !target.TryGetValue(rightId, out var after) ||
                before.Name != after.Name || before.Base != 0 || after.Base != 0 || before.Name == "ElementId")
                return 0;

            var left = before.Fields.Where(f => f.Stored).ToArray();
            var right = after.Fields.Where(f => f.Stored).ToArray();
            if (left.Length != right.Length) return 0;
            long width = 0;
            for (int i = 0; i < left.Length; i++)
            {
                var a = left[i];
                var b = right[i];
                if (a.Name != b.Name || a.Type != b.Type || a.Mods != b.Mods || a.Extra != b.Extra ||
                    a.Fixed != b.Fixed || a.Ref2 != null || b.Ref2 != null || a.Args != null || b.Args != null)
                    return 0;
                int repetitions = a.Mods == 0x10 ? a.Fixed.GetValueOrDefault() : 1;
                if (a.Mods is not (0 or 0x10) || repetitions <= 0) return 0;
                int size = a.Type switch
                {
                    3 => 2,
                    4 or 5 or 6 => 4,
                    7 => 8,
                    14 when a.Ref is int nestedSource && b.Ref is int nestedTarget =>
                        ClassWidth(nestedSource, nestedTarget, depth + 1),
                    _ => 0,
                };
                if (size == 0) return 0;
                width += (long)repetitions * size;
                if (width > int.MaxValue) return 0;
            }
            return widths[(leftId, rightId)] = (int)width;
        }
    }
}
