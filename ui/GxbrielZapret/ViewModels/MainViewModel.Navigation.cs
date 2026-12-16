using GxbrielZapret.Localization;
using GxbrielZapret.Models;
using GxbrielZapret.Mvvm;
using GxbrielZapret.Services.Infrastructure;
using GxbrielZapret.Services.Strategies;

namespace GxbrielZapret.ViewModels;

/// <summary>
/// Where the user is: simple or advanced, which tab, and the first-run walkthrough.
/// </summary>
public sealed partial class MainViewModel
{
    // ---- simple / advanced mode -------------------------------------------

    public bool IsSimpleMode
    {
        get => Settings.SimpleMode;
        set
        {
            if (Settings.SimpleMode == value) return;
            Settings.SimpleMode = value;
            _settingsSvc.Save();
            if (value && (SelectedTabIndex == 2 || SelectedTabIndex == 4))
                SelectedTabIndex = 0;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsAdvancedMode));
            OnPropertyChanged(nameof(ShowServiceChooser));
            OnPropertyChanged(nameof(ShowServiceSetupButton));
            OnPropertyChanged(nameof(ShowNoSelectedServices));
            OnPropertyChanged(nameof(ActiveAutoScope));
            OnPropertyChanged(nameof(ActiveProbeTargets));
            OnPropertyChanged(nameof(ScopeTitle));
            OnPropertyChanged(nameof(HeroButtonText));
            OnPropertyChanged(nameof(HeroSubtitleText));
            if (IsRunning) UpdateMonitor();
            HomeToggleCommand.RaiseCanExecuteChanged();
        }
    }

    public bool IsAdvancedMode => !IsSimpleMode;

    private bool _isServiceChooserOpen;
    public bool IsServiceChooserOpen
    {
        get => _isServiceChooserOpen;
        set
        {
            if (SetField(ref _isServiceChooserOpen, value))
            {
                OnPropertyChanged(nameof(ShowServiceChooser));
                OnPropertyChanged(nameof(ShowServiceSetupButton));
                OnPropertyChanged(nameof(ShowNoSelectedServices));
                OnPropertyChanged(nameof(HeroButtonText));
                RaiseCommandStates();
            }
        }
    }

    public SelectedServices SelectedServices => Settings.SelectedServices;
    public bool ShowServiceChooser => IsSimpleMode && (!Settings.ServiceSelectionCompleted || IsServiceChooserOpen);
    public bool ShowServiceSetupButton => IsSimpleMode && Settings.ServiceSelectionCompleted && !IsServiceChooserOpen;
    public bool HasSelectedServices => Settings.SelectedServices != SelectedServices.None;
    public bool ShowNoSelectedServices => IsSimpleMode && !HasSelectedServices && !ShowServiceChooser;
    public bool ShowWebServiceContent => Settings.SelectedServices != SelectedServices.None;
    public bool ShowYouTubeStatus => Settings.SelectedServices.Includes(SelectedServices.YouTube);
    public bool ShowDiscordStatus => Settings.SelectedServices.Includes(SelectedServices.Discord);
    public bool ShowTelegramCard => Settings.SelectedServices.Includes(SelectedServices.Telegram);
    public bool ShowLeagueStatus => Settings.SelectedServices.Includes(SelectedServices.LeagueOfLegends);
    public bool ShowFortniteStatus => Settings.SelectedServices.Includes(SelectedServices.Fortnite);
    public bool ShowPoe2Status => Settings.SelectedServices.Includes(SelectedServices.PathOfExile2);

    public string SelectedServicesTitle
    {
        get
        {
            var names = new List<string>();
            var selected = Settings.SelectedServices;
            if (selected.Includes(SelectedServices.YouTube)) names.Add("YouTube");
            if (selected.Includes(SelectedServices.Discord)) names.Add("Discord");
            if (selected.Includes(SelectedServices.Telegram)) names.Add("Telegram");
            if (selected.Includes(SelectedServices.LeagueOfLegends)) names.Add("League of Legends");
            if (selected.Includes(SelectedServices.Fortnite)) names.Add("Fortnite");
            if (selected.Includes(SelectedServices.PathOfExile2)) names.Add("Path of Exile 2");
            return names.Count == 0 ? Loc.T("Сервисы не выбраны") : string.Join(" + ", names);
        }
    }

    /// <summary>The scope currently applied to scans and the running watchdog. New Simple selections
    /// are applied to it only while idle, so changing visibility cannot retarget a live engine.</summary>
    public AutoScope ActiveAutoScope =>
        SelectedAutoScope;

    public bool ServiceYouTubeSelected
    {
        get => ShowYouTubeStatus;
        set => SetServiceSelected(SelectedServices.YouTube, value);
    }

    public bool ServiceDiscordSelected
    {
        get => ShowDiscordStatus;
        set => SetServiceSelected(SelectedServices.Discord, value);
    }

    public bool ServiceTelegramSelected
    {
        get => ShowTelegramCard;
        set => SetServiceSelected(SelectedServices.Telegram, value);
    }

    public bool ServiceLeagueSelected
    {
        get => ShowLeagueStatus;
        set => SetServiceSelected(SelectedServices.LeagueOfLegends, value);
    }

    public bool ServiceFortniteSelected
    {
        get => ShowFortniteStatus;
        set => SetServiceSelected(SelectedServices.Fortnite, value);
    }

    public bool ServicePoe2Selected
    {
        get => Settings.SelectedServices.Includes(SelectedServices.PathOfExile2);
        set => SetServiceSelected(SelectedServices.PathOfExile2, value);
    }

    private void SetServiceSelected(SelectedServices service, bool selected)
    {
        SelectedServices next = selected
            ? Settings.SelectedServices | service
            : Settings.SelectedServices & ~service;
        if (next == Settings.SelectedServices) return;

        // A scope change invalidates every in-flight candidate's evidence. Cancel only the scan;
        // never retarget the running watchdog or restart the engine as a visibility side effect.
        bool operationActive = IsAutoSelecting || IsTestingSelectedPreset || IsBlockcheckRunning || IsTransitioning;
        if (operationActive)
            _autoCts?.Cancel();

        Settings.SelectedServices = next;
        _settingsSvc.Save();
        OnPropertyChanged(nameof(SelectedServices));
        OnPropertyChanged(nameof(SelectedServicesTitle));
        OnPropertyChanged(nameof(HasSelectedServices));
        OnPropertyChanged(nameof(ShowNoSelectedServices));
        OnPropertyChanged(nameof(ShowWebServiceContent));
        OnPropertyChanged(nameof(ShowYouTubeStatus));
        OnPropertyChanged(nameof(ShowDiscordStatus));
        OnPropertyChanged(nameof(ShowTelegramCard));
        OnPropertyChanged(nameof(ShowLeagueStatus));
        OnPropertyChanged(nameof(ShowFortniteStatus));
        OnPropertyChanged(nameof(ShowPoe2Status));
        OnPropertyChanged(nameof(ServiceYouTubeSelected));
        OnPropertyChanged(nameof(ServiceDiscordSelected));
        OnPropertyChanged(nameof(ServiceTelegramSelected));
        OnPropertyChanged(nameof(ServiceLeagueSelected));
        OnPropertyChanged(nameof(ServiceFortniteSelected));
        OnPropertyChanged(nameof(ServicePoe2Selected));
        AutoScope? requestedScope = next.ToAutoScope();
        bool mayApplyScope = SelectedServicesExt.ShouldApplyScope(IsRunning, IsRecoveringEngine, operationActive);
        if (mayApplyScope && requestedScope is { } scope && SelectedAutoScope != scope)
            SelectedAutoScope = scope;
        OnPropertyChanged(nameof(ActiveAutoScope));
        OnPropertyChanged(nameof(ActiveProbeTargets));
        OnPropertyChanged(nameof(ScopeTitle));
        if (IsSimpleMode) ResetAutoTargetsForScope();
        OnPropertyChanged(nameof(WorkPresetCount));
        OnPropertyChanged(nameof(UntestedPresetCount));
        OnPropertyChanged(nameof(CanonicalPresetCount));
        OnPropertyChanged(nameof(ProfilePoolSummary));
        OnPropertyChanged(nameof(RecommendedPreset));
        OnPropertyChanged(nameof(HeroButtonText));
        OnPropertyChanged(nameof(HeroSubtitleText));
        if (IsRunning || IsRecoveringEngine)
        {
            if (IsRunning) UpdateMonitor();
            if (requestedScope is { } pendingScope && pendingScope != ActiveAutoScope)
                SimpleStatus = Loc.T("Выбор сервисов сохранён. Новая область будет применена при следующем запуске; текущий обход не менялся.");
        }
        else if (operationActive && requestedScope is { } queuedScope && queuedScope != ActiveAutoScope)
        {
            SimpleStatus = Loc.T("Выбор сервисов сохранён. Текущая проверка отменяется; новый подбор запустится только по нажатию.");
        }
        ApplyPresetsFilter();
        RaiseCommandStates();
    }

    private void SkipServiceSelection()
    {
        if (!Settings.ServiceSelectionCompleted)
        {
            Settings.SelectedServices = SelectedServicesExt.Default;
            OnPropertyChanged(nameof(SelectedServices));
            OnPropertyChanged(nameof(SelectedServicesTitle));
            OnPropertyChanged(nameof(HasSelectedServices));
            OnPropertyChanged(nameof(ShowWebServiceContent));
            OnPropertyChanged(nameof(ShowYouTubeStatus));
            OnPropertyChanged(nameof(ShowDiscordStatus));
            OnPropertyChanged(nameof(ShowTelegramCard));
            OnPropertyChanged(nameof(ShowLeagueStatus));
            OnPropertyChanged(nameof(ShowFortniteStatus));
            OnPropertyChanged(nameof(ShowPoe2Status));
            OnPropertyChanged(nameof(ServiceYouTubeSelected));
            OnPropertyChanged(nameof(ServiceDiscordSelected));
            OnPropertyChanged(nameof(ServiceTelegramSelected));
            OnPropertyChanged(nameof(ServiceLeagueSelected));
            OnPropertyChanged(nameof(ServiceFortniteSelected));
            OnPropertyChanged(nameof(ServicePoe2Selected));
            ApplySelectedServicesScopeWhenIdle();
        }
        if (IsSimpleMode && IsRunning) UpdateMonitor();
        OnPropertyChanged(nameof(ActiveAutoScope));
        OnPropertyChanged(nameof(ActiveProbeTargets));
        OnPropertyChanged(nameof(ScopeTitle));
        OnPropertyChanged(nameof(WorkPresetCount));
        OnPropertyChanged(nameof(UntestedPresetCount));
        OnPropertyChanged(nameof(CanonicalPresetCount));
        OnPropertyChanged(nameof(ProfilePoolSummary));
        OnPropertyChanged(nameof(RecommendedPreset));
        ApplyPresetsFilter();
        RaiseCommandStates();
        CompleteServiceSelection();
    }

    private void CompleteServiceSelection()
    {
        Settings.ServiceSelectionCompleted = true;
        _settingsSvc.Save();
        IsServiceChooserOpen = false;
        OnPropertyChanged(nameof(ShowServiceChooser));
        OnPropertyChanged(nameof(ShowServiceSetupButton));
        OnPropertyChanged(nameof(ShowNoSelectedServices));
        OnPropertyChanged(nameof(HeroButtonText));
        RaiseCommandStates();
    }

    private void ApplySelectedServicesScopeWhenIdle()
    {
        if (!SelectedServicesExt.ShouldApplyScope(IsRunning, IsRecoveringEngine,
                IsAutoSelecting || IsTestingSelectedPreset || IsBlockcheckRunning || IsTransitioning))
            return;
        if (Settings.SelectedServices.ToAutoScope() is { } scope && SelectedAutoScope != scope)
            SelectedAutoScope = scope;
    }

    // ---- top-tab navigation (redesign) ------------------------------------
    // Bound to the TabControl; lets the Home gear jump to Настройки and lets
    // Simple mode lock the view to Главная (the tab strip is hidden there).
    private int _selectedTabIndex;
    public int SelectedTabIndex
    {
        get => _selectedTabIndex;
        set
        {
            if (!SetField(ref _selectedTabIndex, value)) return;

        }
    }

    // Tab order: Главная (0), Стратегии (1), Хостлисты (2), Диагностика (3), Журнал (4), Патчер (5), Настройки (6).
    // These indexes and the TabItem order in MainWindow.xaml must agree: inserting a tab means bumping
    // every index after it, or the Home shortcuts land on the wrong page.

    /// <summary>Index of the Патчер tab.</summary>
    public const int PatcherTabIndex = 5;

    /// <summary>Index of the Настройки tab.</summary>
    internal const int SettingsTabIndex = 6;

    /// <summary>Index of the Стратегии tab.</summary>
    internal const int StrategiesTabIndex = 1;

    /// <summary>The preset the Simple-mode one-click button applies (verified WORK only).</summary>
    public Preset? RecommendedPreset => ShouldUseServiceAwareRanking(out _)
        ? GetBestWorkPreset()
        : Presets.FirstOrDefault(p => p.IsWorkFor(ActiveProbeTargets) && p.IsRecommended)
            ?? Presets.FirstOrDefault(p => p.IsWorkFor(ActiveProbeTargets));

    private string _simpleStatus = "";
    public string SimpleStatus
    {
        get => _simpleStatus;
        private set
        {
            if (SetField(ref _simpleStatus, value))
                OnPropertyChanged(nameof(HeroSubtitleText));
        }
    }

    internal static bool ShouldStartAutoSelectOnPrimaryToggle(bool isSimpleMode, Preset? bestWork, Preset? selectedPreset)
    {
        if (bestWork is not null) return false;
        if (isSimpleMode) return true;
        return selectedPreset is null || (selectedPreset.IsBuiltIn && selectedPreset.IsUntested);
    }

    internal static bool ShouldCancelAutoSelectOnPrimaryToggle(bool isAutoSelecting) => isAutoSelecting;

    internal static bool ShouldVerifyCachedWorkBeforeStart(bool isRunning, bool selectedIsCurrentWork) =>
        !isRunning && selectedIsCurrentWork;

    private async Task PrimaryHeroToggleAsync()
    {
        if (ShouldCancelAutoSelectOnPrimaryToggle(IsAutoSelecting))
        {
            _autoCts?.Cancel();
            return;
        }
        if (IsRecoveringEngine)
        {
            await StopEngineSmoothAsync();
            SimpleStatus = "";
            return;
        }
        if (IsSimpleMode)
        {
            await PrimarySelectedServicesToggleAsync();
            return;
        }

        if (IsRunning)
        {
            await StopEngineSmoothAsync();
            SimpleStatus = "";
            return;
        }

        if (IsInitializing || IsTestingSelectedPreset || IsTransitioning)
            return;

        if (!_updater.IsEngineInstalled && !AppPaths.TryRestoreBundledEngine(out _))
        {
            SimpleStatus = Loc.T("Движок ещё не установлен — дождитесь загрузки.");
            return;
        }

        var bestWork = GetBestWorkPreset() ?? RecommendedPreset;
        if (ShouldStartAutoSelectOnPrimaryToggle(IsSimpleMode, bestWork, SelectedPreset))
        {
            SimpleStatus = Loc.T("Подбираю рабочую стратегию для текущей сети…");
            await RunAutoSelectAsync(showWindow: true);
            return;
        }

        if (bestWork is not null && (IsSimpleMode || SelectedPreset is null || (SelectedPreset.IsBuiltIn && !SelectedPreset.IsWorkFor(ActiveProbeTargets))))
        {
            SelectedPreset = Presets.FirstOrDefault(p => p.Fingerprint == bestWork.Fingerprint) ?? bestWork;
        }

        if (SelectedPreset is null)
        {
            SimpleStatus = Loc.T("Рабочих стратегий пока нет. Запустите подбор.");
            return;
        }

        if (ShouldVerifyCachedWorkBeforeStart(IsRunning, SelectedPreset.IsWorkFor(ActiveProbeTargets)))
        {
            SetAutoStatus(Loc.T("Перепроверяю сохранённую WORK-стратегию для этой сети…"));
            await TestSelectedPresetAsync();
            if (SelectedPresetTestVerdict != GxbrielZapret.Models.DiagStatus.Ok)
            {
                SetAutoStatus(Loc.T("Сохранённая стратегия не подтвердилась. Запускаю быстрый подбор…"));
                await RunFullScanAsync(stopOnFirstPerfect: true);
                return;
            }
        }

        SimpleStatus = Loc.T("Стратегия: «{0}»", Loc.T(SelectedPreset.Name));
        await StartAsync();
    }

    private async Task PrimarySelectedServicesToggleAsync()
    {
        if (ShowServiceChooser) return;
        SelectedServices selected = Settings.SelectedServices;
        if (selected == SelectedServices.None)
        {
            SimpleStatus = Loc.T("Сначала выберите сервисы.");
            IsServiceChooserOpen = true;
            return;
        }
        if (IsInitializing || IsTestingSelectedPreset || IsTransitioning) return;

        ApplySelectedServicesScopeWhenIdle();

        bool wantsWeb = selected.ToAutoScope() is not null;
        bool wantsTelegram = selected.Includes(SelectedServices.Telegram);
        bool webActive = wantsWeb && IsRunning;
        bool telegramActive = wantsTelegram && IsTelegramProxyRunning;
        bool allSelectedMechanismsActive = (!wantsWeb || webActive) && (!wantsTelegram || telegramActive);

        if (allSelectedMechanismsActive && (wantsWeb || wantsTelegram))
        {
            if (webActive) await StopEngineSmoothAsync();
            if (telegramActive) StopTelegramProxy();
            SimpleStatus = Loc.T("Выбранные сервисы выключены.");
            return;
        }

        if (wantsWeb && !webActive)
        {
            if (!_updater.IsEngineInstalled && !AppPaths.TryRestoreBundledEngine(out _))
            {
                SimpleStatus = Loc.T("Движок ещё не установлен — дождитесь загрузки.");
                return;
            }
            var bestWork = GetBestWorkPreset() ?? RecommendedPreset;
            if (bestWork is null)
            {
                SimpleStatus = Loc.T("Подбираю рабочую стратегию для выбранных сервисов…");
                await RunAutoSelectAsync(showWindow: true);
            }
            else
            {
                SelectedPreset = Presets.FirstOrDefault(p => p.Fingerprint == bestWork.Fingerprint) ?? bestWork;
                await StartAsync();
            }
        }
        if (wantsTelegram && !telegramActive)
            StartTelegramProxy();

        var diagnostics = new List<Task>();
        if (selected.Includes(SelectedServices.LeagueOfLegends)) diagnostics.Add(RunRiotDiagnosticsAsync());
        if (selected.Includes(SelectedServices.Fortnite)) diagnostics.Add(RunFortniteDiagnosticsAsync());
        if (diagnostics.Count > 0) await Task.WhenAll(diagnostics);
        if (selected.Includes(SelectedServices.LeagueOfLegends) || selected.Includes(SelectedServices.Fortnite))
            SimpleStatus = Loc.T("Диагностика игр выполнена. Игровой обход включается отдельно в расширенных настройках.");
        else if (wantsTelegram && !wantsWeb)
            SimpleStatus = Loc.T("Локальный прокси Telegram запущен отдельно от системного обхода.");
    }

    private void SimpleToggle() => _ = PrimaryHeroToggleAsync();

    // ---- actionable error modal -------------------------------------------

    private bool _showErrorDialog;
    public bool ShowErrorDialog { get => _showErrorDialog; set => SetField(ref _showErrorDialog, value); }

    private string _errorDialogTitle = "";
    public string ErrorDialogTitle { get => _errorDialogTitle; set => SetField(ref _errorDialogTitle, value); }

    private string _errorDialogMessage = "";
    public string ErrorDialogMessage { get => _errorDialogMessage; set => SetField(ref _errorDialogMessage, value); }

    private string _errorDialogDetails = "";
    public string ErrorDialogDetails
    {
        get => _errorDialogDetails;
        set
        {
            if (SetField(ref _errorDialogDetails, value))
                OnPropertyChanged(nameof(HasErrorDialogDetails));
        }
    }

    public bool HasErrorDialogDetails => !string.IsNullOrWhiteSpace(_errorDialogDetails);

    private bool _showErrorDetails;
    public bool ShowErrorDetails { get => _showErrorDetails; set => SetField(ref _showErrorDetails, value); }

    private string _errorDialogActionText = "";
    public string ErrorDialogActionText
    {
        get => _errorDialogActionText;
        set
        {
            if (SetField(ref _errorDialogActionText, value))
                OnPropertyChanged(nameof(HasErrorDialogAction));
        }
    }

    public bool HasErrorDialogAction => !string.IsNullOrWhiteSpace(_errorDialogActionText);

    private Action? _errorDialogAction;
    public Action? ErrorDialogAction { get => _errorDialogAction; set => _errorDialogAction = value; }

    public RelayCommand CloseErrorDialogCommand => CloseErrorModalCommand;
    public RelayCommand ErrorDialogActionCommand => ErrorModalActionCommand;
    public RelayCommand ToggleErrorDetailsCommand => new(_ => ShowErrorDetails = !ShowErrorDetails);

    public void ShowErrorModal(string title, string message, string? details = null, string? actionText = null, Action? action = null)
    {
        OnUi(() =>
        {
            ErrorDialogTitle = title;
            ErrorDialogMessage = message;
            ErrorDialogDetails = details ?? "";
            ShowErrorDetails = false;
            ErrorDialogActionText = actionText ?? "";
            if (action is not null) _errorDialogAction = action;
            ShowErrorDialog = true;
        });
    }

    private void ExecuteErrorModalAction()
    {
        ShowErrorDialog = false;
        _errorDialogAction?.Invoke();
    }

    // ---- first-run walkthrough --------------------------------------------

    private bool _showHowItWorks;
    /// <summary>Whether the "how it works / app tour" instruction modal is shown.</summary>
    public bool ShowHowItWorks { get => _showHowItWorks; set => SetField(ref _showHowItWorks, value); }

    /// <summary>How long the confirm button is held on the very first launch, so the steps get read
    /// instead of the modal being dismissed reflexively.</summary>
    private const int WelcomeDelaySeconds = 6;

    private bool _showWelcome;
    /// <summary>Whether the first-run walkthrough is shown. Opened once on a fresh install (see
    /// <see cref="MarkWelcomeSeen"/>) and on demand from Настройки → «Показать вводную».</summary>
    public bool ShowWelcome { get => _showWelcome; set => SetField(ref _showWelcome, value); }

    private int _welcomeCountdown;
    /// <summary>Seconds left before the walkthrough can be dismissed; 0 = dismissible right away.</summary>
    public int WelcomeCountdown
    {
        get => _welcomeCountdown;
        private set
        {
            if (!SetField(ref _welcomeCountdown, value)) return;
            OnPropertyChanged(nameof(WelcomeButtonText));
            CloseWelcomeCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>Confirm-button caption, carrying the countdown while it runs.</summary>
    public string WelcomeButtonText =>
        WelcomeCountdown > 0 ? Loc.T("Понятно, начать ({0})", WelcomeCountdown) : Loc.T("Понятно, начать");

    /// <summary>First-run walkthrough is available via Help/Settings, never blocks startup.</summary>
    public bool NeedsWelcome => false;

    /// <summary>
    /// Show the walkthrough. <paramref name="withCountdown"/> only on the genuine first launch —
    /// someone reopening it from Настройки has already been through it and shouldn't be made to wait.
    /// </summary>
    public void OpenWelcome(bool withCountdown)
    {
        ShowWelcome = true;
        WelcomeCountdown = 0;
        if (withCountdown) _ = RunWelcomeCountdownAsync();
    }

    /// <summary>Tick the confirm button's countdown down to zero (UI thread; stops if closed early).</summary>
    private async Task RunWelcomeCountdownAsync()
    {
        WelcomeCountdown = WelcomeDelaySeconds;
        while (WelcomeCountdown > 0)
        {
            await Task.Delay(1000);
            if (!ShowWelcome) { WelcomeCountdown = 0; return; }
            WelcomeCountdown--;
        }
    }

    /// <summary>Remember that the walkthrough was seen, so it doesn't reopen on every launch.</summary>
    private void MarkWelcomeSeen()
    {
        ShowWelcome = false;
        WelcomeCountdown = 0;
        if (Settings.WelcomeShown) return;
        Settings.WelcomeShown = true;
        _settingsSvc.Save();
    }

    /// <summary>Select a specific tried candidate from the pool.</summary>
    private void ApplyScore(AutoScore? score)
    {
        if (score is null) return;
        var p = Presets.FirstOrDefault(x => x.Name == score.Name) ?? _presets.FindByName(score.Name);
        if (p is not null)
        {
            SelectedPreset = p;
            SetAutoStatus(Loc.T("Выбрана стратегия «{0}».", Loc.T(p.Name)));
            Notify?.Invoke("GXBRIEL_ZAPRET", Loc.T("Выбрана стратегия «{0}».", Loc.T(p.Name)));
        }
    }

    /// <summary>Save a candidate as a preset AND start it (or restart with it if already running) —
    /// the one-click "use this one" action from the review popup.</summary>
    private async Task ApplyScoreAndStartAsync(AutoScore? score)
    {
        if (score is null) return;
        ApplyScore(score);
        if (IsRunning) await ApplyStrategyAsync();
        else if (CanStart) await StartAsync();
    }
}
