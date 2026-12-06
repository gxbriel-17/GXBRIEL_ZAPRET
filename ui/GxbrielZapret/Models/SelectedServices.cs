namespace GxbrielZapret.Models;

[Flags]
public enum SelectedServices
{
    None = 0,
    YouTube = 1 << 0,
    Discord = 1 << 1,
    Telegram = 1 << 2,
    LeagueOfLegends = 1 << 3,
    Fortnite = 1 << 4,
}

public static class SelectedServicesExt
{
    public const SelectedServices Default = SelectedServices.YouTube | SelectedServices.Discord;

    public static bool Includes(this SelectedServices selected, SelectedServices service) =>
        (selected & service) == service;

    public static AutoScope? ToAutoScope(this SelectedServices selected)
    {
        bool youtube = selected.Includes(SelectedServices.YouTube);
        bool discord = selected.Includes(SelectedServices.Discord);
        if (youtube && discord) return AutoScope.Both;
        if (youtube) return AutoScope.YouTube;
        if (discord) return AutoScope.Discord;
        return null;
    }

    public static bool ShouldApplyScope(bool isRunning, bool isRecovering, bool operationActive) =>
        !isRunning && !isRecovering && !operationActive;
}
