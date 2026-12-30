namespace RvtIO.Cli;

/// <summary>The <c>--json-class-prefix &lt;text&gt;</c> option: a prefix for the class names the compact JSON export writes.
/// The option is read for every output kind and only the compact JSON export uses it.
/// The <c>--json-class-prefix=&lt;text&gt;</c> form takes the text literally, so a prefix that starts with <c>--</c>
/// (for example one spelled like a switch) can be given without being read as an option.</summary>
internal static class JsonClassPrefixOption
{
    public const string Name = "--json-class-prefix";

    private const string NameWithEquals = Name + "=";

    /// <summary>Reads the option from <paramref name="args"/>. Without the option <paramref name="prefix"/> is empty.
    /// False with <paramref name="error"/> set when the option has no value or is given twice.
    /// <paramref name="valueCount"/> tells how many arguments after the one at an index are its values; they are not
    /// read as this option.</summary>
    public static bool TryParse(string[] args, out string prefix, out string? error, Func<string[], int, int>? valueCount = null)
    {
        prefix = "";
        error = null;
        bool seen = false;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith(NameWithEquals, StringComparison.Ordinal))
            {
                // The text after '=' is the value, even when it starts with "--"; an empty text is an empty prefix.
                if (seen)
                {
                    error = $"{Name} requires exactly one value (the class name prefix).";
                    prefix = "";
                    return false;
                }
                seen = true;
                prefix = args[i][NameWithEquals.Length..];
                continue;
            }
            if (args[i] != Name)
            {
                i += valueCount?.Invoke(args, i) ?? 0;
                continue;
            }
            if (seen || i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                error = $"{Name} requires exactly one value (the class name prefix). "
                    + $"To use a value that starts with '--', write {Name}=<text>.";
                prefix = "";
                return false;
            }
            seen = true;
            prefix = args[++i];
        }
        return true;
    }
}
