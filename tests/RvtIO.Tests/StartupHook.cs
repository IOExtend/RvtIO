using System.Globalization;
using Xunit;

/// <summary>Runs only in a process started with this assembly in DOTNET_STARTUP_HOOKS, before its entry point; the
/// runtime asks for this type name outside any namespace. See SolarStudyOverlayTests.</summary>
internal static class StartupHook
{
    public static void Initialize()
    {
        Assert.Throws<CultureNotFoundException>(() => CultureInfo.GetCultureInfo("en-US"));
        Console.Write(RvtIO.Tests.SolarStudyOverlayTests.BoundaryDateLabels());
    }
}
