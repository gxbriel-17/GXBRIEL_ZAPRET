namespace GxbrielZapret.Models;

[Flags]
public enum HomeServiceSelection
{
    None = 0,
    YouTube = 1,
    Discord = 2,
    Telegram = 4,
    LeagueOfLegends = 8,
    Fortnite = 16,
    Default = YouTube | Discord,
    All = YouTube | Discord | Telegram | LeagueOfLegends | Fortnite
}

public static class HomeServiceSelectionRules
{
    public static bool ShouldApplyScope(bool isRunning, bool isRecovering, bool operationActive) =>
        !isRunning && !isRecovering && !operationActive;

    public static HomeServiceSelection Sanitize(HomeServiceSelection selection) => selection & HomeServiceSelection.All;

    public static AutoScope? ToAutoScope(HomeServiceSelection selection)
    {
        bool youtube = selection.HasFlag(HomeServiceSelection.YouTube);
        bool discord = selection.HasFlag(HomeServiceSelection.Discord);
        if (youtube && discord) return AutoScope.Both;
        if (youtube) return AutoScope.YouTube;
        if (discord) return AutoScope.Discord;
        return null;
    }

    public static HomePrimaryAction PrimaryAction(HomeServiceSelection selection)
    {
        if (ToAutoScope(selection) is not null) return HomePrimaryAction.ManageDpiServices;
        if (selection.HasFlag(HomeServiceSelection.Telegram)) return HomePrimaryAction.ToggleTelegramProxy;
        return selection == HomeServiceSelection.None
            ? HomePrimaryAction.SelectServices
            : HomePrimaryAction.CheckSelectedServices;
    }

    public static HomeServiceSelection FromLegacyOptions(
        bool telegramConfigured,
        bool leagueBypassConfigured,
        bool fortniteBypassConfigured)
    {
        var selection = HomeServiceSelection.Default;
        if (telegramConfigured) selection |= HomeServiceSelection.Telegram;
        if (leagueBypassConfigured) selection |= HomeServiceSelection.LeagueOfLegends;
        if (fortniteBypassConfigured) selection |= HomeServiceSelection.Fortnite;
        return selection;
    }
}

public enum HomePrimaryAction
{
    SelectServices,
    ToggleTelegramProxy,
    CheckSelectedServices,
    ManageDpiServices
}
