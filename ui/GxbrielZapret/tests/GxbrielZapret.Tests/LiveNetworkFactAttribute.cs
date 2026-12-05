using Xunit;

namespace GxbrielZapret.Tests;

/// <summary>
/// Marks a live network / kernel WinDivert integration test.
/// Skipped automatically during autonomous unit test runs unless GXBRIEL_RUN_LIVE_TESTS=1 is set.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class LiveNetworkFactAttribute : FactAttribute
{
    public LiveNetworkFactAttribute()
    {
        if (!string.Equals(Environment.GetEnvironmentVariable("GXBRIEL_RUN_LIVE_TESTS"), "1", StringComparison.Ordinal))
        {
            Skip = "Live network/WinDivert test skipped in autonomous offline mode. Set GXBRIEL_RUN_LIVE_TESTS=1 to run.";
        }
    }
}
