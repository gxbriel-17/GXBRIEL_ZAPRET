using GxbrielZapret.Localization;
using GxbrielZapret.Models;

namespace GxbrielZapret.ViewModels;

public sealed partial class MainViewModel
{
    private HomeServiceSelection _serviceSelectionDraft = HomeServiceSelection.Default;
    private bool _isServiceSelectionOnboarding;
    private bool _showServiceSelectionDialog;

    public bool ShowServiceSelectionDialog
    {
        get => _showServiceSelectionDialog;
        private set => SetField(ref _showServiceSelectionDialog, value);
    }

    public bool NeedsServiceSelection => IsSimpleMode && !Settings.HomeServiceSelectionConfigured;
    public bool IsServiceSelectionOnboarding => _isServiceSelectionOnboarding;

    public bool SelectYouTube
    {
        get => _serviceSelectionDraft.HasFlag(HomeServiceSelection.YouTube);
        set => SetDraftFlag(HomeServiceSelection.YouTube, value);
    }

    public bool SelectDiscord
    {
        get => _serviceSelectionDraft.HasFlag(HomeServiceSelection.Discord);
        set => SetDraftFlag(HomeServiceSelection.Discord, value);
    }

    public bool SelectTelegram
    {
        get => _serviceSelectionDraft.HasFlag(HomeServiceSelection.Telegram);
        set => SetDraftFlag(HomeServiceSelection.Telegram, value);
    }

    public bool SelectLeagueOfLegends
    {
        get => _serviceSelectionDraft.HasFlag(HomeServiceSelection.LeagueOfLegends);
        set => SetDraftFlag(HomeServiceSelection.LeagueOfLegends, value);
    }

    public bool SelectFortnite
    {
        get => _serviceSelectionDraft.HasFlag(HomeServiceSelection.Fortnite);
        set => SetDraftFlag(HomeServiceSelection.Fortnite, value);
    }

    public bool ShowYouTubeStatus => !IsSimpleMode || Settings.SelectedHomeServices.HasFlag(HomeServiceSelection.YouTube);
    public bool ShowDiscordStatus => !IsSimpleMode || Settings.SelectedHomeServices.HasFlag(HomeServiceSelection.Discord);
    public bool ShowTelegramCard => !IsSimpleMode || Settings.SelectedHomeServices.HasFlag(HomeServiceSelection.Telegram);
    public bool ShowLeagueStatus => !IsSimpleMode || Settings.SelectedHomeServices.HasFlag(HomeServiceSelection.LeagueOfLegends);
    public bool ShowFortniteStatus => !IsSimpleMode || Settings.SelectedHomeServices.HasFlag(HomeServiceSelection.Fortnite);

    public HomeServiceSelection SelectedHomeServices => Settings.SelectedHomeServices;
    public bool HasSelectedEngineServices => HomeServiceSelectionRules.ToAutoScope(Settings.SelectedHomeServices) is not null;
    public bool HasSelectedTelegram => Settings.SelectedHomeServices.HasFlag(HomeServiceSelection.Telegram);
    public bool HasSelectedGameServices => Settings.SelectedHomeServices.HasFlag(HomeServiceSelection.LeagueOfLegends) ||
                                           Settings.SelectedHomeServices.HasFlag(HomeServiceSelection.Fortnite);
    public bool IsHomeServiceSelectionEmpty => IsSimpleMode && Settings.SelectedHomeServices == HomeServiceSelection.None;
    public bool CanRunSelectedPrimaryAction => HomeServiceSelectionRules.PrimaryAction(Settings.SelectedHomeServices) switch
    {
        HomePrimaryAction.SelectServices or HomePrimaryAction.ToggleTelegramProxy => true,
        HomePrimaryAction.CheckSelectedServices => !IsQuickChecking && !IsDiagnosing && !IsRiotDiagnosing &&
            !IsFortniteDiagnosing && !IsAutoRunning,
        _ => IsAutoSelecting || (!IsDownloadingEngine && !IsTransitioning &&
            (IsRunning || IsRecoveringEngine || CanStart))
    };

    public string ServiceSelectionEmptyText => Loc.T("Выберите сервисы, которые хотите видеть на главной.");
    public string ServiceSelectionTitle => _isServiceSelectionOnboarding
        ? Loc.T("Какие сервисы вам нужны?")
        : Loc.T("Настроить главную");
    public string ServiceSelectionDismissText => _isServiceSelectionOnboarding
        ? Loc.T("Пропустить")
        : Loc.T("Отмена");

    public void OpenServiceSelection(bool onboarding)
    {
        _isServiceSelectionOnboarding = onboarding;
        _serviceSelectionDraft = onboarding && !Settings.HomeServiceSelectionConfigured
            ? HomeServiceSelection.Default
            : Settings.SelectedHomeServices;
        NotifyDraftChanged();
        OnPropertyChanged(nameof(IsServiceSelectionOnboarding));
        OnPropertyChanged(nameof(ServiceSelectionTitle));
        OnPropertyChanged(nameof(ServiceSelectionDismissText));
        ShowServiceSelectionDialog = true;
    }

    public void SkipServiceSelection()
    {
        if (_isServiceSelectionOnboarding)
            SaveHomeServiceSelection(HomeServiceSelection.Default);
        ShowServiceSelectionDialog = false;
    }

    public void SaveServiceSelection()
    {
        SaveHomeServiceSelection(_serviceSelectionDraft);
        ShowServiceSelectionDialog = false;
    }

    public void CloseServiceSelection()
    {
        ShowServiceSelectionDialog = false;
    }

    private void SetDraftFlag(HomeServiceSelection flag, bool enabled)
    {
        var next = enabled ? _serviceSelectionDraft | flag : _serviceSelectionDraft & ~flag;
        if (next == _serviceSelectionDraft) return;
        _serviceSelectionDraft = next;
        NotifyDraftChanged();
    }

    private void NotifyDraftChanged()
    {
        OnPropertyChanged(nameof(SelectYouTube));
        OnPropertyChanged(nameof(SelectDiscord));
        OnPropertyChanged(nameof(SelectTelegram));
        OnPropertyChanged(nameof(SelectLeagueOfLegends));
        OnPropertyChanged(nameof(SelectFortnite));
    }

    private void SaveHomeServiceSelection(HomeServiceSelection selection)
    {
        selection = HomeServiceSelectionRules.Sanitize(selection);
        Settings.SelectedHomeServices = selection;
        Settings.HomeServiceSelectionConfigured = true;
        _settingsSvc.Save();
        _serviceSelectionDraft = selection;

        OnPropertyChanged(nameof(SelectedHomeServices));
        OnPropertyChanged(nameof(ShowYouTubeStatus));
        OnPropertyChanged(nameof(ShowDiscordStatus));
        OnPropertyChanged(nameof(ShowTelegramCard));
        OnPropertyChanged(nameof(ShowLeagueStatus));
        OnPropertyChanged(nameof(ShowFortniteStatus));
        OnPropertyChanged(nameof(NeedsServiceSelection));
        OnPropertyChanged(nameof(HasSelectedEngineServices));
        OnPropertyChanged(nameof(HasSelectedTelegram));
        OnPropertyChanged(nameof(HasSelectedGameServices));
        OnPropertyChanged(nameof(IsHomeServiceSelectionEmpty));
        OnPropertyChanged(nameof(CanRunSelectedPrimaryAction));
        OnPropertyChanged(nameof(HeroButtonText));
        OnPropertyChanged(nameof(HeroSubtitleText));

        // Selection changes are display preferences. Changing SelectedAutoScope while winws is
        // running also retargets the watchdog and can trigger an automatic strategy switch, so
        // defer that scope change until the user explicitly starts a new scan/session.
        var scope = HomeServiceSelectionRules.ToAutoScope(selection);
        if (scope is not null && HomeServiceSelectionRules.ShouldApplyScope(
                IsRunning, IsRecoveringEngine, IsAutoSelecting || IsTestingSelectedPreset || IsBlockcheckRunning))
            SelectedAutoScope = scope.Value;

        if ((IsAutoSelecting || IsTestingSelectedPreset || IsBlockcheckRunning) && scope is not null)
            SimpleStatus = Loc.T("Выбор сервисов сохранён. Текущая проверка завершится со старой областью; новый подбор запустится только по нажатию.");
        else if ((IsRunning || IsRecoveringEngine) && scope is not null && SelectedAutoScope != scope.Value)
            SimpleStatus = Loc.T("Выбор сервисов сохранён. Новая область будет применена при следующем запуске; текущий обход не менялся.");

        RaiseCommandStates();
    }

    private void ApplySelectedHomeServiceScope()
    {
        var scope = HomeServiceSelectionRules.ToAutoScope(Settings.SelectedHomeServices);
        if (scope is not null && !IsRunning && !IsRecoveringEngine && SelectedAutoScope != scope.Value)
            SelectedAutoScope = scope.Value;
    }

    private void ProbeSelectedHomeScopeInBackground()
    {
        if (HomeServiceSelectionRules.ToAutoScope(Settings.SelectedHomeServices) is { } scope)
            _ = _healthMonitor.ProbeScopeAsync(scope, CancellationToken.None);
    }
}
