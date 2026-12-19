using GxbrielZapret.ViewModels;
using Xunit;

namespace GxbrielZapret.Tests;

public class ScheduledDiagnosticsTests
{
    [Theory]
    [InlineData(false, true, false, false)]
    [InlineData(true, false, false, false)]
    [InlineData(true, true, true, false)]
    [InlineData(true, true, false, true)]
    public void SkipsWithoutConsentOrDuringTransitions(bool enabled, bool running, bool busy, bool shutdown)
        => Assert.False(MainViewModel.CanRunScheduledDiagnostics(enabled, running, busy, shutdown));

    [Fact]
    public void AllowsChecksWithConsentAndRunningEngine()
        => Assert.True(MainViewModel.CanRunScheduledDiagnostics(true, true, false, false));
}
