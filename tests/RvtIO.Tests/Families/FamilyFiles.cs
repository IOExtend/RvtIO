namespace RvtIO.Tests.Families;

/// <summary>The private family files: every .rfa in the folder "families" of a fixture folder. A test that needs them is
/// reported as skipped when there are none.</summary>
internal static class FamilyFiles
{
    public static IReadOnlyList<string> All()
    {
        foreach (string root in TestFiles.Roots())
        {
            string folder = Path.Combine(root, "families");
            if (Directory.Exists(folder) && Directory.GetFiles(folder, "*.rfa") is { Length: > 0 } files)
                return files.Order(StringComparer.Ordinal).ToArray();
        }
        throw TestFiles.Missing("families/*.rfa");
    }
}
