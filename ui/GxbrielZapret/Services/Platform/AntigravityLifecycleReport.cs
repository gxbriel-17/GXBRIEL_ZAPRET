namespace GxbrielZapret.Services.Platform;

public enum AntigravityStageOutcome
{
    NotChecked,
    Passed,
    Failed,
    NotApplicable,
    NotTested,
    BlockedByServer
}

/// <summary>
/// Strictly separates local installation, recognition, write plan, local patch application,
/// Antigravity process route, server account eligibility, and live model response.
/// A local patch or route repair NEVER implies account eligibility or model access.
/// </summary>
public sealed record AntigravityLifecycleReport(
    bool Installed,
    bool Recognized,
    bool ExecutableWritePlan,
    AntigravityStageOutcome LocalPatchApplied,
    AntigravityStageOutcome RouteVerified,
    AntigravityStageOutcome AccountEligible,
    AntigravityStageOutcome ModelResponseConfirmed,
    string RepairKind,
    string Summary)
{
    public static AntigravityLifecycleReport FromStatus(
        AntigravityStatusResult status,
        AntigravityStageOutcome routeVerified = AntigravityStageOutcome.NotTested,
        AntigravityStageOutcome accountEligible = AntigravityStageOutcome.NotTested,
        AntigravityStageOutcome modelResponseConfirmed = AntigravityStageOutcome.NotTested)
    {
        var components = status.Components;
        bool installed = components.Any(c => c.IsFound);
        bool recognized = components.Any(c => c.IsFound && c.State is not ("NotChecked" or "Unknown" or "NotFound"));
        bool writePlan = components.Any(c => c.CanPatch);
        bool anyPatched = components.Any(c => c.IsPatched);

        var localPatchOutcome = !installed
            ? AntigravityStageOutcome.NotApplicable
            : anyPatched
                ? AntigravityStageOutcome.Passed
                : writePlan
                    ? AntigravityStageOutcome.NotTested
                    : AntigravityStageOutcome.NotApplicable;

        string repairKind = writePlan || anyPatched
            ? "BinaryPatch"
            : routeVerified == AntigravityStageOutcome.Passed
                ? "RouteRepair"
                : "None";

        string summary =
            $"Installed={installed}; Recognized={recognized}; WritePlan={writePlan}; " +
            $"LocalPatch={localPatchOutcome}; Route={routeVerified}; Account={accountEligible}; Model={modelResponseConfirmed}";

        return new AntigravityLifecycleReport(
            installed,
            recognized,
            writePlan,
            localPatchOutcome,
            routeVerified,
            accountEligible,
            modelResponseConfirmed,
            repairKind,
            summary);
    }
}
