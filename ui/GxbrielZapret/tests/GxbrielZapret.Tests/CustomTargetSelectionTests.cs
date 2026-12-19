using GxbrielZapret.Models;
using GxbrielZapret.Services.Infrastructure;
using Xunit;

namespace GxbrielZapret.Tests;

public sealed class CustomTargetSelectionTests
{
    [Fact]
    public void NewTargetsAreIncludedAndNotifyWhenChanged()
    {
        var target = new CustomTarget { Name = "example.org" };
        bool notified = false;
        target.PropertyChanged += (_, e) => notified |= e.PropertyName == nameof(CustomTarget.IsIncluded);
        Assert.True(target.IsIncluded);
        target.IsIncluded = false;
        Assert.True(notified);
    }

    [Fact]
    public void ResetPreservesIndependentCopyOfDisabledTargets()
    {
        var settings = new AppSettings { DisabledCustomTargets = new() { "example.org" } };
        var reset = SettingsService.BuildReset(settings);
        Assert.Equal(settings.DisabledCustomTargets, reset.DisabledCustomTargets);
        Assert.NotSame(settings.DisabledCustomTargets, reset.DisabledCustomTargets);
    }
}
