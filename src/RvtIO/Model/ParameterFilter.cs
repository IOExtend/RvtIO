namespace RvtIO.Model;

/// <summary>One entry of a view's filter list (Revit's FilterGraphicSettings): the filter, whether the view shows the elements
/// the filter selects, and whether the filter is switched on for the view.</summary>
internal sealed record ViewFilterSetting(int FilterId, bool Visible, bool Enabled);

/// <summary>
/// A view filter (Revit's ParameterFilterElement) as stored: the categories it applies to and the tree of its rules.
/// An element matches when its category is one of the filter's and the rules hold. The answer is three-valued: a rule of a
/// type that is not read, a parameter the element does not carry and a parameter that is not text leave it undecided
/// (null), and a view hides only what a filter surely matches.
/// </summary>
internal sealed record ParameterFilter(IReadOnlySet<int> Categories, ParameterFilter.Node? Root)
{
    // The class tags of the string rule evaluators FilterStringBeginsWith, FilterStringContains, FilterStringEndsWith and
    // FilterStringEquals.
    internal const int StringBeginsWith = 1887, StringContains = 1889, StringEndsWith = 1890, StringEquals = 1891;

    internal enum NodeKind
    {
        /// <summary>A logical "and" (LogicalAndFilterData) or the rules of one ElementParameterFilterData: all hold.</summary>
        All,
        /// <summary>A logical "or" (LogicalOrFilterData): one holds.</summary>
        Any,
        /// <summary>FilterStringRule: the text of a parameter against a text.</summary>
        StringRule,
        /// <summary>FilterInverseRule: the rule does not hold.</summary>
        Not,
        /// <summary>A rule or filter data of a type that is not read.</summary>
        Unsupported,
    }

    /// <param name="Inverted">The filter data's own "inverted" flag.</param>
    /// <param name="ParameterId">The parameter a string rule reads: a built-in parameter id, or the id of a parameter element.</param>
    /// <param name="Evaluator">The class tag of the rule's evaluator.</param>
    /// <param name="OfType">The parameter is read from the element's type, not from the element.</param>
    internal sealed record Node(NodeKind Kind, bool Inverted = false, IReadOnlyList<Node>? Children = null,
        int ParameterId = 0, int Evaluator = 0, string? Text = null, bool OfType = false);

    /// <summary>Whether the filter selects the element: true or false when the stored rules decide it, null when they do not.</summary>
    internal bool? Matches(Element element)
    {
        if (element.CategoryId is not int category || !Categories.Contains(category)) return false;
        return Root == null ? true : Evaluate(Root, element);
    }

    private static bool? Evaluate(Node node, Element element)
    {
        bool? result = node.Kind switch
        {
            NodeKind.All => AllOf(node.Children, element),
            NodeKind.Any => AnyOf(node.Children, element),
            NodeKind.Not => node.Children is [var inner] ? Negate(Evaluate(inner, element)) : null,
            NodeKind.StringRule => EvaluateString(node, element),
            _ => null,
        };
        return node.Inverted ? Negate(result) : result;
    }

    private static bool? Negate(bool? value) => value is bool known ? !known : null;

    private static bool? AllOf(IReadOnlyList<Node>? children, Element element)
    {
        bool? result = true;
        foreach (var child in children ?? [])
        {
            var value = Evaluate(child, element);
            if (value == false) return false;
            if (value == null) result = null;
        }
        return result;
    }

    // An "or" of nothing has no meaning that is known here, so it is left undecided.
    private static bool? AnyOf(IReadOnlyList<Node>? children, Element element)
    {
        bool? result = children is { Count: > 0 } ? false : null;
        foreach (var child in children ?? [])
        {
            var value = Evaluate(child, element);
            if (value == true) return true;
            if (value == null) result = null;
        }
        return result;
    }

    // Revit's string evaluators compare without regard to case.
    private static bool? EvaluateString(Node node, Element element)
    {
        if (node.OfType || node.Text == null) return null;
        string? value = null;
        foreach (var parameter in element.Parameters)
            if (parameter.Id == node.ParameterId)
            {
                value = parameter.Value as string;
                break;
            }
        if (value == null) return null;
        return node.Evaluator switch
        {
            StringBeginsWith => value.StartsWith(node.Text, StringComparison.OrdinalIgnoreCase),
            StringContains => value.Contains(node.Text, StringComparison.OrdinalIgnoreCase),
            StringEndsWith => value.EndsWith(node.Text, StringComparison.OrdinalIgnoreCase),
            StringEquals => string.Equals(value, node.Text, StringComparison.OrdinalIgnoreCase),
            _ => null,
        };
    }
}
