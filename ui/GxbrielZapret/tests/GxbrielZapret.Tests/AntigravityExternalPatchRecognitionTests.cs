using System.IO;
using System.Text;
using GxbrielZapret.Services.Platform;
using Xunit;

namespace GxbrielZapret.Tests;

public sealed class AntigravityExternalPatchRecognitionTests
{
    private static AntigravityPatchPlan? Detect(string text)
    {
        using var stream = new MemoryStream(Encoding.ASCII.GetBytes("MZ" + new string('_', 64) + text));
        return AntigravityPatchEngine.InspectAlternativePatch(stream);
    }

    [Fact]
    public void AgyUnlockLocalBinaryModificationDoesNotRequireProxyMarker()
    {
        var recognized = Detect("AuthResult_inexigible_more-data");
        Assert.NotNull(recognized);
        Assert.Equal("ExternalPatch", recognized!.State);
        Assert.Empty(recognized.Changes);
        Assert.Contains("независимо", recognized.Details);
    }

    [Fact]
    public void MixedOriginalAndModifiedRequiresManualInspection()
    {
        var recognized = Detect("ineligible|inexigible");
        Assert.NotNull(recognized);
        Assert.Equal("ExternalPartial", recognized!.State);
        Assert.Empty(recognized.Changes);
    }

    [Fact]
    public void ProxyEnvironmentStringAloneIsNotEvidenceOfBinaryEligibilityPatch()
    {
        var recognized = Detect("AG_LS_PROXY https_proxy");
        Assert.NotNull(recognized);
        Assert.Equal("ExternalPartial", recognized!.State);
    }

    [Fact]
    public void NoAlternativePatchMarkersReturnsNull()
    {
        Assert.Null(Detect("official_untouched_fixture"));
    }
}
