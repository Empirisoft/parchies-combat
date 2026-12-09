using System.Runtime.CompilerServices;
using ParchiesCombat;

// Tests that change where settings are kept must not run alongside each other.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace ParchiesCombat.Tests;

/// <summary>
/// Keeps every test away from the real settings.json in the profile: before any test runs, settings are pointed
/// at a throwaway folder, and a test that points them elsewhere puts them back there, never to the profile.
/// </summary>
static class TestHome
{
    public static readonly string Default = Path.Combine(Path.GetTempPath(), "parchies-combat-tests-" + Environment.ProcessId);

    [ModuleInitializer]
    internal static void Init() => Environment.SetEnvironmentVariable("PARCHIES_COMBAT_HOME", Default);

    /// <summary>Points settings at <paramref name="folder"/> until disposed.</summary>
    public static IDisposable Use(string folder)
    {
        Environment.SetEnvironmentVariable("PARCHIES_COMBAT_HOME", folder);
        return new Restore();
    }

    sealed class Restore : IDisposable
    {
        public void Dispose() => Environment.SetEnvironmentVariable("PARCHIES_COMBAT_HOME", Default);
    }
}

public class TestHomeTests
{
    [Fact]
    public void Tests_never_use_the_real_settings()
    {
        var real = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ParchiesCombat");
        Assert.NotEqual(Path.GetFullPath(real), Path.GetFullPath(Settings.Folder));
    }
}
