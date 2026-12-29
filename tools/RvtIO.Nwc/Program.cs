using IOScene;
using RvtIO.Scene;

namespace RvtIO.Nwc;

internal static class Program
{
    private const string Usage = "Usage: RvtIO.Nwc <input.rvt> <output.nwc> [--native]";

    public static int Main(string[] args)
    {
        if (args is ["--help"] or ["-h"])
        {
            Console.Out.WriteLine(Usage);
            return 0;
        }

        bool native = args is [_, _, "--native"];
        if (native)
            args = args[..2];

        if (args is not [var input, var output] ||
            !string.Equals(Path.GetExtension(input), ".rvt", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetExtension(output), ".nwc", StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine(Usage);
            return 1;
        }

        try
        {
            if (File.Exists(output))
                throw new IOException($"The output file already exists: '{output}'.");

            var source = new FileInfo(input);
            long length = source.Length;
            var scene = RvtSceneReader.Read(input, native ? new RvtSceneOptions
            {
                IncludeModelLinesAndReinforcement = true,
                IncludeDatumGeometry = true,
            } : null);
            foreach (var diagnostic in scene.Diagnostics.Where(d => d.Severity != SceneSeverity.Info))
                Console.Error.WriteLine($"RVT {diagnostic.Severity} [{diagnostic.Code}]: {diagnostic.Message}");
            if (scene.Diagnostics.Any(d => d.Severity == SceneSeverity.Error))
                return 2;

            var cache = NwcExport.Build(scene.Document, source.Name, length, source.LastWriteTimeUtc, native, scene.HiddenDatumIds.ToHashSet());
            NwcExport.Save(cache, output, native);
            int lines = cache.Meshes.Count(mesh => mesh.LineIndices.Count != 0);
            string lineCount = lines > 0 ? $" and {lines} line meshes" : "";
            Console.Out.WriteLine($"Exported {cache.Meshes.Count - lines} triangle meshes{lineCount} to '{output}'.");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
            InvalidDataException or NotSupportedException or RvtInputException or RvtLimitException)
        {
            Console.Error.WriteLine(ex.Message);
            return 2;
        }
    }
}
