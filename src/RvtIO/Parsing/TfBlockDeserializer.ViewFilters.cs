using RvtIO.Model;

namespace RvtIO.Parsing;

internal static partial class TfBlockDeserializer
{
    private static bool ReadFlag(Cursor cursor)
    {
        if (cursor.Pos + 1 > cursor.End) throw Fail;
        byte value = cursor.D[cursor.Pos++];
        if (value > 1) throw Fail;
        return value == 1;
    }

    /// <summary>One FilterGraphicSettings of a view's FilterOverrides: the filter id, the two flags and the queued overrides.</summary>
    private static ViewFilterSetting? ReadViewFilterSetting(Cursor cursor, List<TfField> fields, List<(ushort, uint)> queue)
    {
        // A field of an unknown layout keeps its default: the filter then shows what it selects and is not switched on,
        // so it hides nothing.
        int id = 0;
        bool visible = true, enabled = false;
        foreach (var field in fields)
            switch (field)
            {
                case { Declaring: 1877, Name: "m_filterElemId", Type: 14, Mods: 0, Ref: 20 }:
                    id = ReadElementId(cursor);
                    break;
                case { Declaring: 1877, Name: "m_bVisibilityFlag", Type: 1, Mods: 0 }:
                    visible = ReadFlag(cursor);
                    break;
                case { Declaring: 1877, Name: "m_bEnabledFlag", Type: 1, Mods: 0 }:
                    enabled = ReadFlag(cursor);
                    break;
                case { Declaring: 1877, Name: "m_pOverrideGraphicSettings" }:
                    ReadField(cursor, field, queue, 1, null);
                    break;
                default:
                    ReadField(cursor, field, queue, 1, null);
                    break;
            }
        return id > 0 ? new ViewFilterSetting(id, visible, enabled) : null;
    }

    /// <summary>
    /// Reads the objects of a ParameterFilterElement's deferred queue: the category rule, the logical and parameter filter data,
    /// the rules, their value providers and evaluators. The queue is breadth first, so each object's children are the objects
    /// its fields queued; the tree is rebuilt from those ranges once the whole queue was read.
    /// </summary>
    private sealed class ParameterFilterReader
    {
        private sealed class Item
        {
            public ushort Class;
            public int FirstChild, ChildCount;
            public bool Inverted, OfType;
            public HashSet<int>? Categories;
            public int Parameter;
            public string? Text;
        }

        private readonly Dictionary<int, Item> items = [];

        /// <summary>Reads the fields of the queue entry <paramref name="index"/>.</summary>
        public void Read(Cursor cursor, List<TfField> fields, List<(ushort, uint)> queue, int index)
        {
            var item = new Item { Class = queue[index].Item1, FirstChild = queue.Count };
            foreach (var field in fields)
                switch (field)
                {
                    case { Declaring: 1868, Name: "m_categories", Type: 14, Mods: 80, Ref: 20 }:
                        item.Categories = ReadViewIdSet(cursor);
                        break;
                    case { Declaring: 1321, Name: "m_inverted", Type: 1, Mods: 0 }:
                        item.Inverted = ReadFlag(cursor);
                        break;
                    case { Declaring: 1896, Name: "m_ruleString", Type: 8, Mods: 96 }:
                        item.Text = ReadString(cursor);
                        break;
                    case { Declaring: 2894, Name: "m_elemOrSymbol", Type: 4, Mods: 0 }:
                        item.OfType = ReadI32(cursor) != 0;
                        break;
                    case { Declaring: 2894, Name: "m_parameter", Type: 14, Mods: 0, Ref: 20 }:
                        item.Parameter = ReadElementId(cursor);
                        break;
                    default:
                        ReadField(cursor, field, queue, 1, null);
                        break;
                }
            item.ChildCount = queue.Count - item.FirstChild;
            items[index] = item;
        }

        /// <summary>The filter, or null when the queue is not a category rule with at most one rule combination.</summary>
        public ParameterFilter? Build(List<(ushort, uint)> queue)
        {
            int category = queue.FindIndex(entry => entry.Item1 == 1868);
            if (category < 0 || !items.TryGetValue(category, out var categoryItem) || categoryItem.Categories == null) return null;
            int combination = queue.FindIndex(entry => entry.Item1 is 2356 or 2357);
            return new ParameterFilter(categoryItem.Categories, combination < 0 ? null : Convert(queue, combination));
        }

        private ParameterFilter.Node Convert(List<(ushort, uint)> queue, int index)
        {
            var unsupported = new ParameterFilter.Node(ParameterFilter.NodeKind.Unsupported);
            if (!items.TryGetValue(index, out var item)) return unsupported;
            var children = Enumerable.Range(item.FirstChild, item.ChildCount).ToList();
            switch (item.Class)
            {
                case 2356 or 2357 or 1350:
                    return new(item.Class == 2357 ? ParameterFilter.NodeKind.Any : ParameterFilter.NodeKind.All, item.Inverted,
                        children.Select(child => Convert(queue, child)).ToList());
                case 1879 when children.Count == 1:
                    return new(ParameterFilter.NodeKind.Not, false, [Convert(queue, children[0])]);
                case 1896 when children.Count == 2 && queue[children[0]].Item1 == 2894
                    && items.TryGetValue(children[0], out var provider):
                    return new(ParameterFilter.NodeKind.StringRule, false, null, provider.Parameter, queue[children[1]].Item1,
                        item.Text, provider.OfType);
                default:
                    return unsupported;
            }
        }
    }
}
