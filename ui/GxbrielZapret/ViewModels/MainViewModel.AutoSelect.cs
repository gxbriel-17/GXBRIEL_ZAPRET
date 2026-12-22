using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Net.NetworkInformation;
using GxbrielZapret.Localization;
using GxbrielZapret.Models;
using GxbrielZapret.Services.Engine;
using GxbrielZapret.Services.Network;
using GxbrielZapret.Services.Platform;
using GxbrielZapret.Services.Strategies;

namespace GxbrielZapret.ViewModels;

/// <summary>
/// Strategy Selection and Scanning model for GXBRIEL_ZAPRET 1.0.
/// Immutable baseline of 39 entries plus separately identified upstream candidates.
/// States: UNTESTED, TESTING, WORK, BROKEN, INCONCLUSIVE.
/// WORK requires all selected HTTPS targets plus application-flow evidence.
/// Missing test media is INCONCLUSIVE, not proof of failure.
/// - AutoSelect: selects ONLY from WORK pool in deterministic order. If empty: prompts for Full Scan.
/// </summary>
public sealed partial class MainViewModel
{
    private readonly Dictionary<string, DateTime> _watchdogFailedStrategies = new(StringComparer.OrdinalIgnoreCase);
    private static readonly TimeSpan WatchdogStrategyCooldown = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan WatchdogAutoRescanCooldown = TimeSpan.FromMinutes(15);
    private DateTime _lastWatchdogAutoScanUtc = DateTime.MinValue;
    private bool _pendingWatchdogRecoveryAfterGame;
    private bool _isBlockcheckSession;
    public bool IsBlockcheckSession
    {
        get => _isBlockcheckSession;
        private set { if (SetField(ref _isBlockcheckSession, value)) RaiseAutoRunState(); }
    }
    private bool _isBlockcheckRunning;
    public bool IsBlockcheckRunning
    {
        get => _isBlockcheckRunning;
        private set
        {
            if (SetField(ref _isBlockcheckRunning, value))
            {
                OnPropertyChanged(nameof(IsAutoProgressIndeterminate));
                RaiseAutoRunState();
            }
        }
    }
    public bool IsAutoProgressIndeterminate => IsBlockcheckRunning;
    private bool _isAutoSelecting;
    public bool IsAutoSelecting
    {
        get => _isAutoSelecting;
        private set { if (SetField(ref _isAutoSelecting, value)) { RaiseCommandStates(); RaiseAutoRunState(); } }
    }

    private bool _autoScanWasStarted;
    public bool AutoScanWasStarted
    {
        get => _autoScanWasStarted;
        private set
        {
            if (!SetField(ref _autoScanWasStarted, value)) return;
            OnPropertyChanged(nameof(HasAutoScanResults));
            OnPropertyChanged(nameof(AutoPopupTitle));
            OnPropertyChanged(nameof(AutoPopupSubtitle));
        }
    }

    public bool IsAutoRunning => IsAutoSelecting;
    public bool HasAutoScanResults => IsBlockcheckSession || IsAutoRunning || AutoScanWasStarted;
    public bool HasAutoCheckSession => AutoCandidates.Count > 0;

    public string AutoPopupTitle => IsBlockcheckSession ? "blockcheck2 · " + (IsBlockcheckRunning ? Loc.T("Проверка DPI") : Loc.T("Результаты")) : IsAutoRunning
        ? Loc.T("Проверка стратегий")
        : AutoScanWasStarted ? Loc.T("Готово — выбор стратегии") : Loc.T("Сканирование не запускалось");

    public string AutoPopupSubtitle => IsBlockcheckSession
        ? Loc.T("Один профиль для этой сети. Комбинация правил перепроверяется на HTTPS, передаче видеоданных YouTube и WebSocket Gateway Discord. Голос не проверяется.") : IsAutoRunning
        ? Loc.T("WORK требует проверки выбранных сервисов: HTTPS, видеоданных YouTube и/или WebSocket Discord. Голос и длительное воспроизведение не проверяются.")
        : AutoScanWasStarted
            ? Loc.T("Проверка завершена. WORK подтверждает выбранные HTTPS-цели и передачу видеоданных YouTube и/или Gateway Discord. Голос не проверен.")
            : Loc.T("Стратегии не проверялись. Причина указана ниже; восстановите соединение и повторите проверку.");

    private void RaiseAutoRunState()
    {
        OnPropertyChanged(nameof(IsAutoRunning));
        OnPropertyChanged(nameof(HasAutoScanResults));
        OnPropertyChanged(nameof(HeroButtonText));
        OnPropertyChanged(nameof(HasAutoCheckSession));
        OnPropertyChanged(nameof(AutoPopupTitle));
        OnPropertyChanged(nameof(AutoPopupSubtitle));
        OnPropertyChanged(nameof(AutoStatsSummary));
    }

    private string _autoStatusText = Loc.T("«Полный скан» проверит {0} стратегий каталога. «WORK-пул» перепроверит найденные стратегии.", ReferenceStrategyCatalog.All.Count);
    public string AutoStatusText { get => _autoStatusText; private set => SetField(ref _autoStatusText, value); }

    private void SetAutoStatus(string s) { AutoStatusText = s; SimpleStatus = s; }

    private AutoScope _selectedAutoScope = AutoScope.Both;
    public AutoScope SelectedAutoScope
    {
        get => _selectedAutoScope;
        set
        {
            if (IsAutoSelecting || IsTestingSelectedPreset) return;
            if (!SetField(ref _selectedAutoScope, value)) return;
            Settings.SelectedStrategyScope = value;
            _settingsSvc.Save();
            OnPropertyChanged(nameof(ScopeBoth));
            OnPropertyChanged(nameof(ScopeDiscord));
            OnPropertyChanged(nameof(ScopeYouTube));
            OnPropertyChanged(nameof(ScopeTitle));
            ResetAutoTargetsForScope();
            OnPropertyChanged(nameof(WorkPresetCount));
            OnPropertyChanged(nameof(UntestedPresetCount));
            OnPropertyChanged(nameof(CanonicalPresetCount));
            OnPropertyChanged(nameof(ProfilePoolSummary));
            OnPropertyChanged(nameof(AutoSelectPrimaryText));
            OnPropertyChanged(nameof(AutoSelectPrimaryTooltip));
            RaiseAutoRunState();
            RaiseCommandStates();
            ApplyPresetsFilter();
            UpdateMonitor();
        }
    }

    public bool ScopeBoth { get => SelectedAutoScope == AutoScope.Both; set { if (value) SelectedAutoScope = AutoScope.Both; } }
    public bool ScopeDiscord { get => SelectedAutoScope == AutoScope.Discord; set { if (value) SelectedAutoScope = AutoScope.Discord; } }
    public bool ScopeYouTube { get => SelectedAutoScope == AutoScope.YouTube; set { if (value) SelectedAutoScope = AutoScope.YouTube; } }

    public string ScopeTitle => IsSimpleMode ? SelectedServicesTitle : Loc.T(SelectedAutoScope.Title());
    private IReadOnlyList<string> ActiveProbeTargets => ActiveAutoScope.GoalHosts();

    private void ResetAutoTargetsForScope()
    {
        AutoTargets.Clear();
        foreach (var h in ActiveProbeTargets) AutoTargets.Add(h);
        CheckTargets.Clear();
        foreach (var h in ActiveProbeTargets) CheckTargets.Add(new CheckTargetRow(h));
    }

    internal void SetAutoSelectPopupHarnessState()
    {
        AutoCandidates.Clear();
        for (int i = 1; i <= ReferenceStrategyCatalog.All.Count; i++)
        {
            var row = new AutoCandidateRow(Loc.T("Стратегия {0}", i));
            row.State = i < 14 ? AutoCandidateState.Done : i == 14 ? AutoCandidateState.Running : AutoCandidateState.Pending;
            AutoCandidates.Add(row);
        }

        AutoTargets.Clear();
        foreach (var h in ActiveProbeTargets) AutoTargets.Add(h);

        CheckTargets.Clear();
        foreach (var host in AutoTargets)
        {
            CheckTargets.Add(new CheckTargetRow(host)
            {
                Http = DiagStatus.Timeout,
                Tls12 = DiagStatus.Skip,
                Tls13 = DiagStatus.Skip
            });
        }

        PassedStrategies.Clear();
        Verdicts.Clear();
        IsAutoSelecting = true;
        CurrentCandidateName = Loc.T("GX-B03: Flowseal ALT10 Combo");
        AutoProbeDetail = "Видеоданные YouTube · замер 2/3 · 9 с · до тайм-аута 16 с\nYouTube: 1232 / 2048 КиБ · 4,85 Мбит/с · первые данные 380 мс";
        AutoProgress = 14d / ReferenceStrategyCatalog.All.Count;
        AutoProgressText = Loc.T("{0}/{1} стратегий", 14, ReferenceStrategyCatalog.All.Count);
        SetAutoStatus(Loc.T("Проверяю стратегию на {0} выбранных HTTPS-целях.", ActiveProbeTargets.Count));
        AutoPassedCount = 0;
        AutoFailedCount = 13;
    }

    private double _autoProgress;
    public double AutoProgress { get => _autoProgress; set => SetField(ref _autoProgress, value); }

    private string _autoProgressText = "";
    public string AutoProgressText { get => _autoProgressText; set => SetField(ref _autoProgressText, value); }

    private int _autoPassedCount;
    public int AutoPassedCount { get => _autoPassedCount; private set { if (SetField(ref _autoPassedCount, value)) OnPropertyChanged(nameof(AutoStatsSummary)); } }

    private int _autoFailedCount;
    public int AutoFailedCount { get => _autoFailedCount; private set { if (SetField(ref _autoFailedCount, value)) OnPropertyChanged(nameof(AutoStatsSummary)); } }
    private int _autoInconclusiveCount;
    public int AutoInconclusiveCount { get => _autoInconclusiveCount; private set { if (SetField(ref _autoInconclusiveCount, value)) OnPropertyChanged(nameof(AutoStatsSummary)); } }

    private static bool IsCanonicalPreset(Preset p) =>
        p.ReferenceId is not null && ReferenceStrategyCatalog.All.Any(r =>
            string.Equals(r.Id, p.ReferenceId, StringComparison.OrdinalIgnoreCase));

    private IEnumerable<Preset> CanonicalPresets => Presets.Where(IsCanonicalPreset);

    public int CanonicalPresetCount => ReferenceStrategyCatalog.All.Count;
    public string FullScanButtonText => Loc.T("Полный скан ({0})", CanonicalPresetCount);
    public string FullScanTooltip => Loc.T("Проверить {0} стратегий: HTTPS, видеоданные YouTube и Gateway Discord для выбранных сервисов.", CanonicalPresetCount);
    public string CatalogDescription => Loc.T("Каталог: {0} стратегий, включая {1} дополнительных upstream-кандидатов", CanonicalPresetCount, ReferenceStrategyCatalog.Extensions.Count);
    private bool ShouldUseServiceAwareRanking(out IReadOnlyList<SelectedServices> selected)
    {
        selected = Settings.SelectedServices.ToServiceList();
        if (selected.Count == 0) return false;
        if (selected.Any(s => s is not SelectedServices.YouTube and not SelectedServices.Discord))
            return true;
        string key = string.Join(",", selected.OrderBy(x => x).Select(x => (int)x));
        return _presets.ReferencePresets.Any(p => p.ServiceAssessments.ContainsKey(key));
    }

    public int WorkPresetCount => ShouldUseServiceAwareRanking(out _)
        ? GetRankedSelectedServicePresets().Count(x => x.Rank.Eligible)
        : CanonicalPresets.Count(p => p.IsWorkFor(ActiveProbeTargets));
    private bool IsUntestedForActiveTargets(Preset p)
    {
        if (p.IsUntested) return true;
        if (!p.IsWork) return false;
        var selected = Settings.SelectedServices.ToServiceList();
        if (selected.Count == 0) return !p.IsWorkFor(ActiveProbeTargets);
        string key = string.Join(",", selected.OrderBy(x => x).Select(x => (int)x));
        return !p.ServiceAssessments.TryGetValue(key, out var assessment) ||
            !assessment.AllEvidence.All(e => e.IsCurrent(DateTimeOffset.UtcNow, TimeSpan.FromMinutes(5))) ||
            !ServiceAwareCandidateRanker.Rank([assessment], selected.Select(service =>
                new ServiceAssessmentWeight(service, GetServicePriority(service))).ToArray(),
                DateTimeOffset.UtcNow, TimeSpan.FromMinutes(5)).Single().Eligible;
    }
    public int UntestedPresetCount => CanonicalPresets.Count(IsUntestedForActiveTargets);
    public int FailedPresetCount => CanonicalPresets.Count(p => p.IsFailed);
    public int BrokenPresetCount => FailedPresetCount;

    public string ProfilePoolSummary => Loc.T("Каталог: {0} · Все цели: {1} · Не прошли: {2} · Не проверены: {3}",
        CanonicalPresetCount, WorkPresetCount, FailedPresetCount, UntestedPresetCount);

    public string AutoSelectPrimaryText => WorkPresetCount > 0
        ? Loc.T("Выбрать из WORK ({0})", WorkPresetCount)
        : Loc.T("Быстрый подбор");

    public string AutoSelectPrimaryTooltip => WorkPresetCount > 0
        ? Loc.T("Выбрать проверенную рабочую стратегию из пула WORK.")
        : Loc.T("Для выбранных целей нет проверенных стратегий. Запустить быстрый подбор до первой рабочей стратегии.");

    public string AutoStatsSummary
    {
        get
        {
            int total = AutoCandidates.Count;
            if (IsBlockcheckSession) return IsBlockcheckRunning
                ? "blockcheck2 · " + CurrentCandidateName
                : Loc.T("blockcheck2 завершён · Проверенных стратегий: {0}", PassedStrategies.Count);
            if (total == 0) return "";
            int done = AutoCandidates.Count(c => c.IsDone);
            return Loc.T("Проверено: {0}/{1} · WORK: {2} · BROKEN: {3} · Не подтверждено: {4}", done, total, AutoPassedCount, AutoFailedCount, AutoInconclusiveCount);
        }
    }

    private string _autoProbeDetail = "";
    public string AutoProbeDetail { get => _autoProbeDetail; private set => SetField(ref _autoProbeDetail, value); }
    private int _probeProgressGeneration;
    private Action<string> CreateProbeProgress()
    {
        int generation = ++_probeProgressGeneration;
        AutoProbeDetail = "Подготовка проверки…";
        return text => OnUi(() =>
        {
            if (IsAutoRunning && generation == _probeProgressGeneration) AutoProbeDetail = text;
        });
    }

    private string _currentCandidateName = "";
    public string CurrentCandidateName
    {
        get => _currentCandidateName;
        private set { if (SetField(ref _currentCandidateName, value) && IsBlockcheckSession) OnPropertyChanged(nameof(AutoStatsSummary)); }
    }

    private int _autoCursor = -1;

    private void MarkCandidateRunning(string name)
    {
        CurrentCandidateName = name;
        CheckTargets.Clear();
        foreach (var h in ActiveProbeTargets)
            CheckTargets.Add(new CheckTargetRow(h));

        for (int i = 0; i < AutoCandidates.Count; i++)
        {
            if (AutoCandidates[i].Name == name)
            {
                AutoCandidates[i].State = AutoCandidateState.Running;
                _autoCursor = i;
                return;
            }
        }

        var newRow = new AutoCandidateRow(name) { State = AutoCandidateState.Running };
        AutoCandidates.Add(newRow);
        _autoCursor = AutoCandidates.Count - 1;
    }

    private void OnHostProbed(string host, bool ok)
    {
        foreach (var t in CheckTargets)
        {
            if (string.Equals(t.Host, host, StringComparison.OrdinalIgnoreCase))
            {
                var status = ok ? DiagStatus.Ok : DiagStatus.Fail;
                t.Http = status;
                t.Tls12 = DiagStatus.Skip;
                t.Tls13 = DiagStatus.Skip;
                return;
            }
        }
    }

    private ProbeLaunchOptions CurrentProbeLaunchOptions => new(ActiveHostlistPath, Settings.GameFilter,
        Settings.LeagueTcp2099Bypass, Settings.RiotEntitlementsBypass,
        Settings.RiotXmppChatBypass, Settings.FortniteBypass, Settings.YouTubeWindowSizeOverride,
        YouTubeWsProfileService.ParseMode(Settings.YouTubeWsActionMode));

    private void EnsureProbeContext(string network, AutoScope scope, string optionsKey)
    {
        if (NetworkFingerprint.Current() != network || ActiveAutoScope != scope ||
            CurrentProbeLaunchOptions.VerificationKey(EffectiveBypassAllSites, Settings.DisableQuic) != optionsKey)
            throw new InvalidOperationException("Сеть, цели или настройки изменились во время проверки. Повторите скан.");
    }

    internal static AutoScore ScoreFromCanonicalResult(Canonical5ProbeResult res) =>
        new(
            res.StrategyName,
            res.PassCount,
            res.TotalCount - res.PassCount,
            res.TotalCount,
            Hosts: res.Probes
                .Select(p => new AutoHostResult(
                    p.Key,
                    DiagStatus.Skip,
                    DiagStatus.Skip,
                    p.Value ? DiagStatus.Ok : DiagStatus.Fail))
                .ToList(),
            ApplicationVerified: res.IsWork,
            VerificationSummary: res.Summary, Assessment: res.ServiceAssessment, TotalMs: res.PhaseTimings?.TotalMs);

    private void ShowCanonicalProbeResult(Canonical5ProbeResult res)
    {
        CurrentCandidateName = res.StrategyName;
        CheckTargets.Clear();
        foreach (var target in ActiveProbeTargets)
        {
            bool ok = res.Probes.TryGetValue(target, out bool passed) && passed;
            CheckTargets.Add(new CheckTargetRow(target)
            {
                Http = ok ? DiagStatus.Ok : DiagStatus.Fail,
                Tls12 = DiagStatus.Skip,
                Tls13 = DiagStatus.Skip
            });
        }
    }

    /// <summary>
    /// Deterministic ordering of WORK strategies:
    /// Repeated service checks must pass; prefer lower worst-request latency, then catalog order.
    /// </summary>
    public Preset? GetBestWorkPreset()
    {
        if (ShouldUseServiceAwareRanking(out _))
            return GetRankedSelectedServicePresets().Where(x => x.Rank.Eligible).Select(x => x.Preset).FirstOrDefault();

        var workPresets = _presets.ReferencePresets.Where(p => p.IsWorkFor(ActiveProbeTargets)).ToList();
        if (workPresets.Count == 0) return null;

        var refOrder = ReferenceStrategyCatalog.All
            .Select((r, idx) => (r.Id, Index: idx))
            .ToDictionary(x => x.Id, x => x.Index, StringComparer.OrdinalIgnoreCase);

        return FinalistStabilityService.RankWorkPresets(workPresets, ActiveAutoScope, refOrder).FirstOrDefault();
    }

    private IReadOnlyList<(Preset Preset, ServiceCandidateRank Rank)> GetRankedSelectedServicePresets()
    {
        var selected = Settings.SelectedServices.ToServiceList();
        if (selected.Count == 0) return [];
        string key = string.Join(",", selected.OrderBy(x => x).Select(x => (int)x));
        var weights = selected.Select(service => new ServiceAssessmentWeight(service, GetServicePriority(service))).ToArray();
        var candidates = _presets.ReferencePresets
            .Where(p => p.ServiceAssessments.TryGetValue(key, out var assessment) &&
                assessment.MeetsSelectedServices(selected) &&
                assessment.AllEvidence.All(e => e.IsCurrent(DateTimeOffset.UtcNow, TimeSpan.FromMinutes(5))))
            .Select(p => (Preset: p, Assessment: p.ServiceAssessments[key]))
            .ToArray();
        var ranks = ServiceAwareCandidateRanker.Rank(candidates.Select(x => x.Assessment).ToArray(), weights,
            DateTimeOffset.UtcNow, TimeSpan.FromMinutes(5),
            currentCandidateId: SelectedPreset?.ReferenceId ?? SelectedPreset?.Fingerprint);
        var rankById = ranks.ToDictionary(x => x.CandidateId, StringComparer.OrdinalIgnoreCase);
        return candidates.Select(x => (x.Preset, Rank: rankById[x.Assessment.CandidateId]))
            .OrderByDescending(x => x.Rank.Eligible).ThenByDescending(x => x.Rank.Score).ToArray();
    }

    /// <summary>
    /// AutoSelect: Selects the best strategy from WORK pool.
    /// If WORK pool is empty, displays message: "Рабочие стратегии не найдены. Выполните полный скан."
    /// </summary>
    public async Task RunAutoSelectAsync(bool showWindow = true)
    {
        if (IsAutoSelecting || IsTestingSelectedPreset || IsTransitioning) return;
        if (IsSimpleMode && Settings.SelectedServices.ToServiceList().Count == 0)
        {
            SetAutoStatus(Loc.T("Подбор стратегии доступен после выбора хотя бы одного сервиса."));
            return;
        }
        ApplySelectedServicesScopeWhenIdle();
        var selectedServices = Settings.SelectedServices.ToServiceList();
        if (selectedServices.Count == 0)
        {
            SetAutoStatus(Loc.T("Подбор стратегии доступен после выбора хотя бы одного сервиса."));
            return;
        }

        string networkFingerprint = NetworkFingerprint.Current() ?? "default";
        ReloadPresets(networkFingerprint);
        var selectedKey = string.Join(",", selectedServices.OrderBy(x => x).Select(x => (int)x));
        var weights = selectedServices.Select(service => new ServiceAssessmentWeight(service, GetServicePriority(service))).ToArray();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var ranked = _presets.ReferencePresets
            .Where(p => p.ServiceAssessments.TryGetValue(selectedKey, out var assessment) &&
                p.IsWorkFor(ActiveProbeTargets) && assessment.MeetsSelectedServices(selectedServices) &&
                assessment.AllEvidence.All(e => e.IsCurrent(now, TimeSpan.FromMinutes(5))))
            .Select(p => p.ServiceAssessments[selectedKey])
            .ToArray();
        var ranking = ServiceAwareCandidateRanker.Rank(ranked, weights, now, TimeSpan.FromMinutes(5));
        var best = ranking.FirstOrDefault(item => item.Eligible)?.CandidateId is { } id
            ? _presets.ReferencePresets.FirstOrDefault(p => (p.ReferenceId ?? p.Fingerprint) == id)
            : null;
        if (best is not null)
        {
            SelectedPreset = Presets.FirstOrDefault(p => p.Fingerprint == best.Fingerprint) ?? best;
            SetAutoStatus(Loc.T("Выбрана рабочая стратегия «{0}» ({1}).", best.Name, best.ProbeScore));
            Notify?.Invoke("GXBRIEL_ZAPRET", AutoStatusText);
            if (CanApplyStrategy) await ApplyStrategyAsync();
            return;
        }

        // No candidate has fresh evidence for this exact selected service set: run a full comparison.
        SetAutoStatus(Loc.T("Рабочих стратегий для этой сети пока нет. Запускаю быстрый подбор…"));
        Notify?.Invoke("GXBRIEL_ZAPRET", Loc.T("Запуск быстрого подбора стратегии для текущей сети…"));
        if (showWindow)
            await RunFullScanAsync(stopOnFirstPerfect: false);
    }

    /// <summary>
    /// Scans reference baseline strategies against mandatory endpoints.
    /// stopOnFirstPerfect = true: Fast Pick mode, scans the ordered reference catalog and
    /// compares every verified WORK candidate found, then ranks their repeated measurements.
    /// stopOnFirstPerfect = false: Full Scan mode, scans the complete catalog.
    /// </summary>
    internal static bool ShouldContinueFastPickAfterBaseline(BaselineCheckStatus status) =>
        status is not (BaselineCheckStatus.NetworkOffline or BaselineCheckStatus.NotNeeded);

    public async Task RunFullScanAsync(bool stopOnFirstPerfect = false)
    {
        if (IsInitializing || IsAutoSelecting || IsTestingSelectedPreset || IsTransitioning || IsDiagnosing) return;
        var selectedServices = Settings.SelectedServices.ToServiceList();
        if (IsSimpleMode && selectedServices.Count == 0)
        {
            SetAutoStatus(Loc.T("Сканирование доступно после выбора хотя бы одного сервиса."));
            return;
        }
        ApplySelectedServicesScopeWhenIdle();
        if (selectedServices.Count == 0) selectedServices = [SelectedServices.YouTube, SelectedServices.Discord];
        bool selectedGame = selectedServices.Any(s => s is SelectedServices.PathOfExile2 or SelectedServices.LeagueOfLegends or SelectedServices.Fortnite);
        bool activeGameSession = selectedGame && (Poe2DiagnosticsService.DetectGamePids().Count > 0 ||
            FortniteDiagnosticsService.IsFortniteRunning() || RiotDiagnosticsService.IsActiveGameMatchRunning());
        if (activeGameSession)
        {
            SetAutoStatus(Loc.T("Обнаружена активная игровая сессия. Автоподбор отложен, чтобы не переключать стратегию во время игры."));
            return;
        }
        IsBlockcheckSession = false;
        if (!_updater.IsEngineInstalled)
        {
            SetAutoStatus(Loc.T("Движок ещё не установлен — дождитесь загрузки."));
            return;
        }

        string networkFp = NetworkFingerprint.Current() ?? "default";
        var webServices = selectedServices.Where(s => s is SelectedServices.YouTube or SelectedServices.Discord).ToArray();
        var scope = webServices.Length == 0 ? AutoScope.SelectedServices : webServices.Length == 2
            ? AutoScope.Both : webServices[0] == SelectedServices.YouTube ? AutoScope.YouTube : AutoScope.Discord;
        var targets = scope == AutoScope.SelectedServices ? Array.Empty<string>() : scope.GoalHosts();
        var selectedServiceWeights = selectedServices.Select(service =>
            new ServiceAssessmentWeight(service, GetServicePriority(service))).ToArray();
        var rawCandidates = _presets.ReferencePresets.ToList();
        var candidates = stopOnFirstPerfect
            ? BuildFastPickOrder(rawCandidates, targets)
            : rawCandidates;
        var launchOptions = CurrentProbeLaunchOptions;
        bool bypassAll = EffectiveBypassAllSites, disableQuic = Settings.DisableQuic;
        string optionsKey = launchOptions.VerificationKey(bypassAll, disableQuic);

        AutoCandidates.Clear();
        foreach (var c in candidates)
        {
            AutoCandidates.Add(new AutoCandidateRow(c.Name));
        }

        AutoTargets.Clear();
        foreach (var h in targets) AutoTargets.Add(h);
        CheckTargets.Clear();
        PassedStrategies.Clear();
        Verdicts.Clear();
        AutoScanWasStarted = false;
        AutoPassedCount = 0;
        AutoFailedCount = 0;
        AutoInconclusiveCount = 0;
        CurrentCandidateName = "";
        _autoCursor = -1;
        AutoProgress = 0;
        AutoProgressText = Loc.T("0/{0} стратегий", candidates.Count);
        OnPropertyChanged(nameof(AutoStatsSummary));

        IsAutoSelecting = true;
        _autoCts = new CancellationTokenSource();
        _healthMonitor.StopWatchdog();
        _healthMonitor.Reset();


        var previousPreset = RunningPreset ?? _engine.ActivePreset;
        bool wasRunning = IsRunning;
        bool wasAttachedExternal = _engine.IsAttachedToExternalProcess;
        bool startWinner = false;
        try
        {
            Notify?.Invoke("GXBRIEL_ZAPRET", Loc.T("Проверка стратегий запущена. Окно можно свернуть."));
            AutoCheckStarted?.Invoke();
            if (wasRunning)
            {
                AppendLog(wasAttachedExternal
                    ? Loc.T("Остановка старого managed winws перед сканированием…")
                    : Loc.T("Остановка движка для сканирования…"));
                await Task.Run(() => _engine.Stop());
                await Task.Delay(300, _autoCts.Token);
            }

            SetAutoStatus(Loc.T("Очищаю окружение перед сканированием…"));
            using var cleanupCts = CancellationTokenSource.CreateLinkedTokenSource(_autoCts.Token);
            cleanupCts.CancelAfter(TimeSpan.FromSeconds(10));
            var cleanup = await new BypassCleanupService().StopAndVerifyCleanAsync(cleanupCts.Token);
            if (!cleanup.Clean)
            {
                SetAutoStatus(cleanup.Message);
                ShowErrorModal(
                    Loc.T("Окружение не очищено"),
                    Loc.T("Скан остановлен: перед проверкой не должно быть активного winws/GoodbyeDPI."),
                    string.Join(Environment.NewLine, cleanup.Remaining));
                return;
            }

            SetAutoStatus(Loc.T("Базовая проверка сети без обхода…"));
            using var probeSvc = new Canonical5ProbeService();
            var serviceProbeRunner = new SelectedServiceProbeRunner(_tgProxy);
            var baselineServices = await serviceProbeRunner.MeasureBaselineOffAsync(selectedServices, _autoCts.Token);
            AppendLog($"[Baseline OFF/Application] {baselineServices.Status}: {baselineServices.Summary}");
            if (baselineServices.Status == BaselineCheckStatus.NotNeeded && serviceProbeRunner.CanSkipStrategySearch(selectedServices))
            {
                SetAutoStatus(baselineServices.Summary);
                return;
            }
            if (baselineServices.Status is BaselineCheckStatus.NetworkOffline or BaselineCheckStatus.Unavailable)
            {
                SetAutoStatus(baselineServices.Summary);
                return;
            }
            if (stopOnFirstPerfect && selectedServices.All(s => s is SelectedServices.YouTube or SelectedServices.Discord))
            {
                SetAutoStatus(Loc.T("Базовая проверка сети без обхода…"));
                var baseline = await probeSvc.MeasureBaselineOffAsync(scope, _autoCts.Token, CreateProbeProgress());
                AppendLog($"[Baseline OFF] {baseline.Status}: {baseline.Summary}");
                if (!ShouldContinueFastPickAfterBaseline(baseline.Status))
                {
                    SetAutoStatus(baseline.Summary);
                    if (baseline.Status == BaselineCheckStatus.NetworkOffline)
                    {
                        Notify?.Invoke("GXBRIEL_ZAPRET", baseline.Summary);
                        return;
                    }
                    if (baseline.Status == BaselineCheckStatus.NotNeeded)
                    {
                        SimpleStatus = Loc.T("Обход не требуется — сервисы уже работают");
                        Notify?.Invoke("GXBRIEL_ZAPRET", baseline.Summary);
                        return;
                    }
                }
                else if (baseline.Status is BaselineCheckStatus.Inconclusive or BaselineCheckStatus.Unavailable)
                {
                    AppendLog(Loc.T("[Baseline OFF] Базовая проверка без обхода не подтвердила прямой доступ — продолжаю подбор среди 39 стратегий."));
                }
            }
            AutoScanWasStarted = true;
            var scanWatch = System.Diagnostics.Stopwatch.StartNew();

            int? firstWorkIndex = null;
            long? timeToFirstWorkMs = null;
            var finalists = new List<(Preset Preset, Canonical5ProbeResult FirstResult, List<FinalistAttemptSample> Samples)>();
            for (int i = 0; i < candidates.Count; i++)
            {
                _autoCts.Token.ThrowIfCancellationRequested();
                var preset = candidates[i];
                EnsureProbeContext(networkFp, scope, optionsKey);
                MarkCandidateRunning(preset.Name);

                string etaString = "";
                if (i >= 2)
                {
                    double avgMs = (double)scanWatch.ElapsedMilliseconds / i;
                    int remaining = candidates.Count - i;
                    var eta = TimeSpan.FromMilliseconds(avgMs * remaining);
                    etaString = $" · ~{eta:mm\\:ss} осталось";
                }

                SetAutoStatus(stopOnFirstPerfect
                    ? Loc.T("[{0}/{1}] Быстрый подбор: {2}{3}…", i + 1, candidates.Count, preset.Name, etaString)
                    : Loc.T("[{0}/{1}] Проверка: {2}{3}…", i + 1, candidates.Count, preset.Name, etaString));

                var res = await probeSvc.EvaluateCandidateAsync(
                    preset,
                    (host, ok) => OnUi(() => OnHostProbed(host, ok)),
                    _autoCts.Token,
                    bypassAll, targets, disableQuic, scope, launchOptions, CreateProbeProgress(),
                    ct => serviceProbeRunner.AssessCandidateAsync(preset.ReferenceId ?? preset.Fingerprint,
                        selectedServices, ct, baselineServices.Evidence));

                EnsureProbeContext(networkFp, scope, optionsKey);

                ++_probeProgressGeneration;
                AutoProbeDetail = res.Flows?.Summary ?? res.Summary;
                ShowCanonicalProbeResult(res);
                AppendLog(res.StrategyName + ": " + res.Summary);
                if (res.CheckUnavailable) throw new InvalidOperationException(res.Summary);

                var serviceAssessment = res.ServiceAssessment ?? new ServiceCandidateAssessment(
                    preset.ReferenceId ?? preset.Fingerprint,
                    new Dictionary<SelectedServices, IReadOnlyList<ServiceProbeEvidence>>(), DateTimeOffset.UtcNow);
                foreach (var evidence in serviceAssessment.AllEvidence)
                    AppendLog($"[ServiceFlow] {evidence.Service}/{evidence.Stage}={evidence.Status}: {evidence.Detail}");
                var ranking = ServiceAwareCandidateRanker.Rank([serviceAssessment], selectedServiceWeights,
                    DateTimeOffset.UtcNow, TimeSpan.FromMinutes(5));
                bool serviceFlowVerified = ranking.Count == 1 && ranking[0].Eligible &&
                    serviceAssessment.MeetsSelectedServices(selectedServices);
                bool serviceOnlyScope = scope == AutoScope.SelectedServices;
                bool webFlowVerified = serviceOnlyScope || serviceFlowVerified;
                bool isTargetWork = serviceOnlyScope
                    ? serviceFlowVerified
                    : res.IsWork && webFlowVerified && serviceFlowVerified && res.PassCount == res.TotalCount
                        && ActiveProbeTargets.All(t => res.Probes.TryGetValue(t, out bool ok) && ok);

                string newStatus = isTargetWork ? "WORK" : res.IsInconclusive || !serviceFlowVerified || serviceOnlyScope ? "INCONCLUSIVE" : "BROKEN";
                string reason = isTargetWork
                    ? $"verified_{scope.Title()}_{res.PassCount}_of_{res.TotalCount}_services_{serviceAssessment.SelectionKey}"
                    : $"{(newStatus == "INCONCLUSIVE" ? "inconclusive" : "failed")}_{scope.Title()}_{res.PassCount}_of_{res.TotalCount}_services_{serviceAssessment.SelectionKey}";

                _presets.UpdateStrategyProbeState(
                    preset,
                    newStatus,
                    reason,
                    res.Probes,
                    res.PassCount,
                    res.TotalCount,
                    res.LatencyMs,
                    networkFp, res.Flows, optionsKey, serviceAssessment: serviceAssessment);

                var score = ScoreFromCanonicalResult(res);
                if (_autoCursor >= 0 && _autoCursor < AutoCandidates.Count)
                {
                    AutoCandidates[_autoCursor].Apply(score);
                }

                AutoProgress = (double)(i + 1) / candidates.Count;
                AutoProgressText = Loc.T("{0}/{1} стратегий", i + 1, candidates.Count);

                if (isTargetWork)
                {
                    AutoPassedCount++;
                    PassedStrategies.Add(score);
                    firstWorkIndex ??= i;
                    timeToFirstWorkMs ??= scanWatch.ElapsedMilliseconds;
                    finalists.Add((preset, res, new List<FinalistAttemptSample> { SampleFromResult(res) }));
                }
                else if (res.IsInconclusive || !serviceFlowVerified || serviceOnlyScope)
                {
                    AutoInconclusiveCount++;
                }
                else
                {
                    AutoFailedCount++;
                }

                AutoProgress = (double)(i + 1) / candidates.Count;
                string progressEta = "";
                if (i >= 2)
                {
                    double avgMs = (double)scanWatch.ElapsedMilliseconds / (i + 1);
                    int remaining = candidates.Count - (i + 1);
                    var eta = TimeSpan.FromMilliseconds(avgMs * remaining);
                    progressEta = $" · прошло {scanWatch.Elapsed:mm\\:ss}, осталось ~{eta:mm\\:ss}";
                }
                AutoProgressText = Loc.T("{0}/{1} стратегий{2}", i + 1, candidates.Count, progressEta);
                OnPropertyChanged(nameof(AutoStatsSummary));
            }

            var finalistsToRecheck = stopOnFirstPerfect ? finalists : finalists.ToList();
            if (scope == AutoScope.SelectedServices)
                finalistsToRecheck = finalistsToRecheck.OrderByDescending(f =>
                    ServiceAwareCandidateRanker.Rank([f.Preset.ServiceAssessments.GetValueOrDefault(
                        string.Join(",", selectedServices.OrderBy(x => x).Select(x => (int)x))) ??
                        new ServiceCandidateAssessment(f.Preset.ReferenceId ?? f.Preset.Fingerprint,
                            new Dictionary<SelectedServices, IReadOnlyList<ServiceProbeEvidence>>(), DateTimeOffset.UtcNow)],
                        selectedServiceWeights, DateTimeOffset.UtcNow, TimeSpan.FromMinutes(5))[0].Score ?? double.NegativeInfinity).ToList();
            var stabilityMetrics = await RecheckFinalistsAsync(
                probeSvc, finalistsToRecheck, networkFp, scope, targets, bypassAll, disableQuic,
                launchOptions, optionsKey, stopOnFirstPerfect, scanWatch, timeToFirstWorkMs,
                baselineServices.Evidence, _autoCts.Token);

            ReloadPresets(networkFp);

            int workCount = WorkPresetCount;
            if (workCount > 0)
            {
                string chosenSelectionKey = string.Join(",", selectedServices.OrderBy(x => x).Select(x => (int)x));
                var candidatePool = _presets.ReferencePresets
                    .Where(p => p.ServiceAssessments.ContainsKey(chosenSelectionKey))
                    .Select(p => p.ServiceAssessments[chosenSelectionKey])
                    .ToArray();
                var winnerRank = ServiceAwareCandidateRanker.Rank(candidatePool, selectedServiceWeights,
                    DateTimeOffset.UtcNow, TimeSpan.FromMinutes(5)).FirstOrDefault(x => x.Eligible);
                var winner = winnerRank is null ? null : _presets.ReferencePresets.FirstOrDefault(p =>
                    (p.ReferenceId ?? p.Fingerprint) == winnerRank.CandidateId);
                if (winner is not null)
                {
                    ScanProbeLog.AppendStabilitySummary(winner.ReferenceId ?? winner.Fingerprint, winner.Status, stabilityMetrics);
                    SelectedPreset = Presets.FirstOrDefault(p => p.Fingerprint == winner.Fingerprint) ?? winner;
                    if (PassedStrategies.LastOrDefault(s => string.Equals(s.Name, winner.Name, StringComparison.OrdinalIgnoreCase)) is { } winnerScore)
                    {
                        CurrentCandidateName = winnerScore.Name;
                        CheckTargets.Clear();
                        foreach (var h in winnerScore.HostList)
                        {
                            CheckTargets.Add(new CheckTargetRow(h.Host)
                            {
                                Http = h.Https,
                                Tls12 = h.Tls12,
                                Tls13 = h.Tls13
                            });
                        }
                    }
                    SetAutoStatus(stopOnFirstPerfect
                        ? Loc.T("Быстрый подбор завершён: выбрана «{0}».", winner.Name)
                        : Loc.T("Полный скан: {0} WORK / {1} BROKEN / {2} не подтверждено. Выбрана «{3}».",
                            workCount, AutoFailedCount, AutoInconclusiveCount, winner.Name));
                    Notify?.Invoke("GXBRIEL_ZAPRET", AutoStatusText);
                    startWinner = true;
                }
            }
            else
            {
                ScanProbeLog.AppendStabilitySummary(null, "NO_WORK", stabilityMetrics);
                FilterMode = PresetFilterMode.All;
                SelectedPreset = GetBestWorkPreset() ?? Presets.FirstOrDefault();
                SetAutoStatus(Loc.T("Скан: {0} BROKEN / {1} не подтверждено. WORK не найден; подробные причины — в журнале.", AutoFailedCount, AutoInconclusiveCount));
                Notify?.Invoke("GXBRIEL_ZAPRET", AutoStatusText);
            }
        }
        catch (OperationCanceledException)
        {
            SetAutoStatus(stopOnFirstPerfect
                ? Loc.T("Быстрый подбор остановлен пользователем.")
                : Loc.T("Полный скан остановлен пользователем."));
            ReloadPresets(networkFp);
        }
        catch (Exception ex)
        {
            SetAutoStatus(stopOnFirstPerfect
                ? Loc.T("Ошибка быстрого подбора: {0}", ex.Message)
                : Loc.T("Ошибка полного скана: {0}", ex.Message));
            ReloadPresets(networkFp);
        }
        finally
        {
            IsAutoSelecting = false;
            _autoCts?.Dispose();
            _autoCts = null;
            AutoCheckFinished?.Invoke();
            if (!startWinner && wasRunning && previousPreset is not null)
                SelectedPreset = previousPreset;
            if ((startWinner || (wasRunning && previousPreset is not null)) && CanStart)
            {
                await StartAsync();
                if (startWinner && IsRunning)
                {
                    bool verified = await VerifyPostApplyServiceFlowsAsync();
                    if (!verified && previousPreset is not null &&
                        !ReferenceEquals(SelectedPreset, previousPreset) && CanStart)
                    {
                        AppendLog("[PostApply] Проверка победителя не подтверждена; возвращаю резервную стратегию.");
                        await Task.Run(() => _engine.Stop());
                        SelectedPreset = previousPreset;
                        await StartAsync();
                        SetAutoStatus(Loc.T("Проверка после применения не пройдена. Возвращена предыдущая стратегия."));
                    }
                }
            }
        }
    }

    private async Task<bool> VerifyPostApplyServiceFlowsAsync()
    {
        var selected = Settings.SelectedServices.ToServiceList();
        var preset = SelectedPreset;
        if (selected.Count == 0 || preset is null) return false;
        string key = string.Join(",", selected.OrderBy(x => x).Select(x => (int)x));
        if (!preset.ServiceAssessments.TryGetValue(key, out var prior)) return false;

        try
        {
            SetAutoStatus(Loc.T("Проверяю выбранные сервисы после применения стратегии…"));
            var postApply = await new SelectedServiceProbeRunner(_tgProxy)
                .AssessCandidateAsync(preset.ReferenceId ?? preset.Fingerprint, selected, CancellationToken.None,
                    prior.BaselineServices);
            var mergedServices = prior.Services.ToDictionary(pair => pair.Key,
                pair => (IReadOnlyList<ServiceProbeEvidence>)pair.Value.ToArray());
            foreach (var pair in postApply.Services)
            {
                var previous = mergedServices.GetValueOrDefault(pair.Key) ?? [];
                mergedServices[pair.Key] = previous.Concat(pair.Value.Select(evidence =>
                    evidence with { Stage = ServiceProbeStage.PostApply })).ToArray();
            }
            var completed = new ServiceCandidateAssessment(prior.CandidateId, mergedServices,
                DateTimeOffset.UtcNow, key, prior.BaselineServices);
            var weights = selected.Select(service => new ServiceAssessmentWeight(service,
                GetServicePriority(service))).ToArray();
            var rank = ServiceAwareCandidateRanker.Rank([postApply], weights, DateTimeOffset.UtcNow,
                TimeSpan.FromMinutes(5)).Single();
            bool passed = postApply.MeetsSelectedServices(selected) && rank.Eligible;
            string status = passed ? "WORK" : "INCONCLUSIVE";
            string reason = passed ? $"post_apply_verified_{key}" : $"post_apply_inconclusive_{key}";

            _presets.UpdateStrategyProbeState(preset, status, reason, preset.ProbeResults,
                preset.PassCount, preset.TotalCount, preset.LatencyMs,
                NetworkFingerprint.Current() ?? "default", serviceAssessment: completed,
                successfulRepeats: passed ? Math.Max(1, preset.SuccessfulRepeats) : 0,
                repeatCount: passed ? Math.Max(1, preset.RepeatCount) : 0);
            SetAutoStatus(passed
                ? Loc.T("Стратегия применена; выбранные сервисы прошли контроль после запуска.")
                : Loc.T("Стратегия запущена, но контроль выбранных сервисов после запуска остался не подтверждён."));
            return passed;
        }
        catch (Exception ex)
        {
            SetAutoStatus(Loc.T("Стратегия запущена; постпроверка сервисов не завершилась: {0}", ex.Message));
            AppendLog("[PostApply] " + ex);
            return false;
        }
    }

    private static FinalistAttemptSample SampleFromResult(Canonical5ProbeResult res) =>
        new(res.IsWork, res.IsInconclusive, res.LatencyMs, res.Flows?.YouTubeVideo.MegabitsPerSecond,
            res.PhaseTimings?.TotalMs ?? 0, res.CheckUnavailable);

    private async Task<ScanStabilityMetrics> RecheckFinalistsAsync(
        Canonical5ProbeService probeSvc,
        List<(Preset Preset, Canonical5ProbeResult FirstResult, List<FinalistAttemptSample> Samples)> finalists,
        string networkFp,
        AutoScope scope,
        IReadOnlyList<string> targets,
        bool bypassAll,
        bool disableQuic,
        ProbeLaunchOptions launchOptions,
        string optionsKey,
        bool fastPick,
        Stopwatch scanWatch,
        long? timeToFirstWorkMs,
        IReadOnlyDictionary<SelectedServices, IReadOnlyList<ServiceProbeEvidence>>? baselineServices,
        CancellationToken ct)
    {
        int cap = FinalistStabilityService.FastPickMaxFinalists;
        var shortlist = finalists
            .OrderBy(f => f.FirstResult.LatencyMs > 0 ? f.FirstResult.LatencyMs : long.MaxValue)
            .ThenByDescending(f => scope != AutoScope.Discord ? f.FirstResult.Flows?.YouTubeVideo.MegabitsPerSecond ?? -1 : 0)
            .Take(cap)
            .ToList();

        int attempted = 0, passed = 0;
        long? timeToStableWorkMs = null;

        if (shortlist.Count == 0)
            return new ScanStabilityMetrics(0, 0, null, timeToFirstWorkMs, null);

        if (RiotDiagnosticsService.IsActiveGameMatchRunning() || Poe2DiagnosticsService.DetectGamePids().Count > 0 || FortniteDiagnosticsService.IsFortniteRunning())
        {
            AppendLog("[Стабильность финалистов] Активен игровой матч (LoL/Valorant/Fortnite) — повторная проверка WinDivert пропущена.");
            return new ScanStabilityMetrics(0, 0, null, timeToFirstWorkMs, timeToFirstWorkMs);
        }

        for (int idx = 0; idx < shortlist.Count; idx++)
        {
            ct.ThrowIfCancellationRequested();
            if (RiotDiagnosticsService.IsActiveGameMatchRunning())
            {
                AppendLog("[Стабильность финалистов] Обнаружен активный игровой матч — прерываю оставшиеся повторные проверки.");
                break;
            }

            var (preset, firstRes, samples) = shortlist[idx];
            Canonical5ProbeResult latestPass = firstRes;
            ServiceCandidateAssessment latestServiceAssessment =
                preset.ServiceAssessments.GetValueOrDefault(string.Join(",", Settings.SelectedServices.ToServiceList().OrderBy(x => x).Select(x => (int)x)))
                ?? new ServiceCandidateAssessment(preset.ReferenceId ?? preset.Fingerprint,
                    new Dictionary<SelectedServices, IReadOnlyList<ServiceProbeEvidence>>(), DateTimeOffset.UtcNow);

            for (int round = 2; round <= 3; round++)
            {
                EnsureProbeContext(networkFp, scope, optionsKey);
                SetAutoStatus(Loc.T("Повторная проверка стабильности финалиста ({0}/{1}, попытка {2}): {3}…",
                    idx + 1, shortlist.Count, round, preset.Name));

                var recheck = await probeSvc.EvaluateCandidateAsync(
                    preset,
                    (host, ok) => OnUi(() => OnHostProbed(host, ok)),
                    ct,
                    bypassAll, targets, disableQuic, scope, launchOptions, CreateProbeProgress(),
                    token => new SelectedServiceProbeRunner(_tgProxy).AssessCandidateAsync(
                        preset.ReferenceId ?? preset.Fingerprint, Settings.SelectedServices.ToServiceList(), token, baselineServices));

                latestServiceAssessment = recheck.ServiceAssessment ?? latestServiceAssessment;

                EnsureProbeContext(networkFp, scope, optionsKey);
                var servicePass = scope == AutoScope.SelectedServices &&
                    latestServiceAssessment.MeetsSelectedServices(Settings.SelectedServices.ToServiceList());
                var serviceHasHardFailure = scope == AutoScope.SelectedServices &&
                    latestServiceAssessment.AllEvidence.Any(x => x.Status == ServiceProbeStatus.Failed);
                var sample = scope == AutoScope.SelectedServices
                    ? new FinalistAttemptSample(servicePass, !servicePass && !serviceHasHardFailure,
                        latestServiceAssessment.AllEvidence.Where(x => x.LatencyMs.HasValue)
                            .Select(x => x.LatencyMs!.Value).DefaultIfEmpty(0).Max(),
                        VideoMbps: null, DurationMs: recheck.PhaseTimings?.TotalMs ?? 0,
                        CheckUnavailable: recheck.CheckUnavailable)
                    : SampleFromResult(recheck);
                samples.Add(sample);
                attempted++;
                if (sample.Passed)
                {
                    passed++;
                    latestPass = recheck;
                }

                AppendLog($"[Финалист {round}/3] {preset.Name}: {recheck.Status} · {recheck.Summary}");

                // Pass #2 confirmed PASS or hard FAIL settles 2-pass decision immediately;
                // only a transient/inconclusive pass #2 consumes tiebreaker #3.
                if (sample.Passed || !recheck.IsInconclusive)
                    break;
            }

            var verdict = FinalistStabilityService.EvaluateFinalistStability(samples);
            var evidence = verdict.KeepWork ? latestPass : firstRes;
            bool servicesPass = latestServiceAssessment.MeetsSelectedServices(Settings.SelectedServices.ToServiceList());
            bool selectedSetHasRepeatedMetrics = latestServiceAssessment.AllEvidence.All(e =>
                e.Status == ServiceProbeStatus.NotMeasured || e.LatencyMs.HasValue && e.P95Ms.HasValue && e.LossRate.HasValue);
            bool serviceWinner = verdict.KeepWork && servicesPass && selectedSetHasRepeatedMetrics;
            string finalStatus = serviceWinner ? "WORK" : verdict.KeepWork ? "INCONCLUSIVE" : verdict.Status;
            string reason = verdict.KeepWork
                ? serviceWinner
                    ? $"verified_{scope.Title()}_{evidence.PassCount}_of_{evidence.TotalCount}_stable_{verdict.SuccessfulRepeats}_of_{verdict.RepeatCount}"
                    : "service_stability_or_quality_metrics_incomplete"
                : verdict.Reason;
            _presets.UpdateStrategyProbeState(
                preset,
                finalStatus,
                reason,
                evidence.Probes,
                evidence.PassCount,
                evidence.TotalCount,
                verdict.MedianLatencyMs > 0 ? verdict.MedianLatencyMs : evidence.LatencyMs,
                networkFp,
                evidence.Flows,
                optionsKey,
                verdict.SuccessfulRepeats,
                verdict.RepeatCount,
                verdict.MedianVideoMbps,
                latestServiceAssessment);

            if (serviceWinner)
                timeToStableWorkMs ??= scanWatch.ElapsedMilliseconds;
        }

        double? passRate = attempted > 0 ? Math.Round((double)passed / attempted, 3) : null;
        AppendLog($"[Метрики скана] recheck_pass_rate={(passRate.HasValue ? passRate.Value.ToString("0.000") : "n/a")} " +
                  $"time_to_first_WORK={timeToFirstWorkMs?.ToString() ?? "n/a"}ms time_to_STABLE_WORK={timeToStableWorkMs?.ToString() ?? "n/a"}ms");

        return new ScanStabilityMetrics(attempted, passed, passRate, timeToFirstWorkMs, timeToStableWorkMs);
    }

    /// <summary>
    /// RECHECK WORK: Tests ONLY strategies currently in the WORK pool.
    /// If 5/5 PASS -> remains WORK.
    /// If < 5/5 -> demoted to BROKEN (WORK pool decreases).
    /// BROKEN and UNTESTED do NOT participate.
    /// </summary>
    public async Task RecheckWorkPoolAsync()
    {
        if (IsInitializing || IsAutoSelecting || IsTestingSelectedPreset || IsTransitioning || IsDiagnosing) return;
        if (IsSimpleMode && Settings.SelectedServices.ToAutoScope() is null)
        {
            SetAutoStatus(Loc.T("Проверка пула доступна после выбора YouTube и/или Discord."));
            return;
        }
        ApplySelectedServicesScopeWhenIdle();
        if (ActiveProbeTargets.Count == 0)
        {
            SetAutoStatus(Loc.T("Проверка пула доступна после выбора YouTube и/или Discord."));
            return;
        }
        IsBlockcheckSession = false;
        if (!_updater.IsEngineInstalled)
        {
            SetAutoStatus(Loc.T("Движок ещё не установлен."));
            return;
        }

        string networkFp = NetworkFingerprint.Current() ?? "default";
        ReloadPresets(networkFp);
        var workCandidates = _presets.ReferencePresets.Where(p => p.IsWorkFor(ActiveProbeTargets)).ToList();
        var scope = ActiveAutoScope;
        var targets = scope.GoalHosts();
        var launchOptions = CurrentProbeLaunchOptions;
        bool bypassAll = EffectiveBypassAllSites, disableQuic = Settings.DisableQuic;
        string optionsKey = launchOptions.VerificationKey(bypassAll, disableQuic);
        if (workCandidates.Count == 0)
        {
            SetAutoStatus(Loc.T("Рабочие стратегии не найдены. Выполните полный скан."));
            Notify?.Invoke("GXBRIEL_ZAPRET", Loc.T("Рабочие стратегии не найдены. Выполните полный скан."));
            return;
        }

        AutoCandidates.Clear();
        foreach (var c in workCandidates)
        {
            AutoCandidates.Add(new AutoCandidateRow(c.Name));
        }

        AutoTargets.Clear();
        foreach (var h in ActiveProbeTargets) AutoTargets.Add(h);
        CheckTargets.Clear();
        PassedStrategies.Clear();
        Verdicts.Clear();
        AutoPassedCount = 0;
        AutoFailedCount = 0;
        AutoInconclusiveCount = 0;
        CurrentCandidateName = "";
        _autoCursor = -1;
        AutoProgress = 0;
        AutoProgressText = Loc.T("0/{0} WORK", workCandidates.Count);
        AutoScanWasStarted = true;
        OnPropertyChanged(nameof(AutoStatsSummary));

        IsAutoSelecting = true;
        _autoCts = new CancellationTokenSource();
        _healthMonitor.StopWatchdog();
        _healthMonitor.Reset();


        var previousPreset = RunningPreset ?? _engine.ActivePreset;
        bool wasRunning = IsRunning;
        bool startWinner = false;
        try
        {
            Notify?.Invoke("GXBRIEL_ZAPRET", Loc.T("Перепроверка WORK-стратегий запущена. Окно можно свернуть."));
            AutoCheckStarted?.Invoke();
            if (wasRunning)
            {
                AppendLog(Loc.T("Остановка движка для перепроверки WORK…"));
                await Task.Run(() => _engine.Stop());
                await Task.Delay(300, _autoCts.Token);
            }

            var cleanup = await new BypassCleanupService().StopAndVerifyCleanAsync(_autoCts.Token);
            if (!cleanup.Clean)
            {
                SetAutoStatus(cleanup.Message);
                return;
            }

            using var probeSvc = new Canonical5ProbeService();

            for (int i = 0; i < workCandidates.Count; i++)
            {
                _autoCts.Token.ThrowIfCancellationRequested();
                var preset = workCandidates[i];
                EnsureProbeContext(networkFp, scope, optionsKey);
                MarkCandidateRunning(preset.Name);
                SetAutoStatus(Loc.T("[{0}/{1}] Recheck WORK: {2}…", i + 1, workCandidates.Count, preset.Name));

                var res = await probeSvc.EvaluateCandidateAsync(
                    preset,
                    (host, ok) => OnUi(() => OnHostProbed(host, ok)),
                    _autoCts.Token,
                    bypassAll, targets, disableQuic, scope, launchOptions, CreateProbeProgress());

                EnsureProbeContext(networkFp, scope, optionsKey);

                ++_probeProgressGeneration;
                AutoProbeDetail = res.Flows?.Summary ?? res.Summary;
                ShowCanonicalProbeResult(res);
                AppendLog(res.StrategyName + ": " + res.Summary);
                if (res.CheckUnavailable) throw new InvalidOperationException(res.Summary);

                bool isTargetWork = res.IsWork && res.Flows?.Passes(scope) == true && res.PassCount == res.TotalCount
                    && ActiveProbeTargets.All(t => res.Probes.TryGetValue(t, out bool ok) && ok);

                string newStatus = res.Status;
                string reason = isTargetWork
                    ? $"verified_{scope.Title()}_{res.PassCount}_of_{res.TotalCount}"
                    : $"{(res.IsInconclusive ? "inconclusive" : "failed")}_{scope.Title()}_{res.PassCount}_of_{res.TotalCount}";

                _presets.UpdateStrategyProbeState(
                    preset,
                    newStatus,
                    reason,
                    res.Probes,
                    res.PassCount,
                    res.TotalCount,
                    res.LatencyMs,
                    networkFp, res.Flows, optionsKey);

                var score = ScoreFromCanonicalResult(res);
                if (_autoCursor >= 0 && _autoCursor < AutoCandidates.Count)
                {
                    AutoCandidates[_autoCursor].Apply(score);
                }

                if (isTargetWork)
                {
                    AutoPassedCount++;
                    PassedStrategies.Add(score);
                }
                else if (res.IsInconclusive)
                {
                    AutoInconclusiveCount++;
                }
                else
                {
                    AutoFailedCount++;
                }

                AutoProgress = (double)(i + 1) / workCandidates.Count;
                AutoProgressText = Loc.T("{0}/{1} WORK", i + 1, workCandidates.Count);
                OnPropertyChanged(nameof(AutoStatsSummary));
            }

            ReloadPresets();

            int remainingWork = WorkPresetCount;
            if (remainingWork > 0)
            {
                var winner = GetBestWorkPreset();
                if (winner is not null)
                {
                    SelectedPreset = Presets.FirstOrDefault(p => p.Fingerprint == winner.Fingerprint) ?? winner;
                    if (PassedStrategies.LastOrDefault(s => string.Equals(s.Name, winner.Name, StringComparison.OrdinalIgnoreCase)) is { } winnerScore)
                    {
                        CurrentCandidateName = winnerScore.Name;
                        CheckTargets.Clear();
                        foreach (var h in winnerScore.HostList)
                        {
                            CheckTargets.Add(new CheckTargetRow(h.Host)
                            {
                                Http = h.Https,
                                Tls12 = h.Tls12,
                                Tls13 = h.Tls13
                            });
                        }
                    }
                    SetAutoStatus(Loc.T("Recheck завершён: {0} осталось в WORK. Выбрана «{1}».", remainingWork, winner.Name));
                    Notify?.Invoke("GXBRIEL_ZAPRET", AutoStatusText);
                    startWinner = true;
                }
            }
            else
            {
                SetAutoStatus(Loc.T("Рабочие стратегии не найдены. Выполните полный скан."));
                Notify?.Invoke("GXBRIEL_ZAPRET", AutoStatusText);
            }
        }
        catch (OperationCanceledException)
        {
            SetAutoStatus(Loc.T("Recheck остановлен пользователем."));
            ReloadPresets();
        }
        catch (Exception ex)
        {
            SetAutoStatus(Loc.T("Ошибка Recheck: {0}", ex.Message));
            ReloadPresets();
        }
        finally
        {
            IsAutoSelecting = false;
            _autoCts?.Dispose();
            _autoCts = null;
            AutoCheckFinished?.Invoke();
            if (!startWinner && wasRunning && previousPreset is not null)
                SelectedPreset = previousPreset;
            if ((startWinner || (wasRunning && previousPreset is not null)) && CanStart)
                await StartAsync();
        }
    }

    /// <summary>
    /// Handles Watchdog failure without mutating the verified WORK pool. A short connectivity drop,
    /// startup race, DNS hiccup, or provider wobble must not erase Full Scan results.
    /// </summary>
    public async Task HandleActiveStrategyFailureAsync()
    {
        if (!Settings.AutoHeal || !IsRunning || IsAutoSelecting || IsTestingSelectedPreset || IsTransitioning) return;

        await Task.Yield();
        if (!Settings.AutoHeal || !IsRunning || IsAutoSelecting || IsTestingSelectedPreset || IsTransitioning) return;

        if (ShouldDeferWatchdogForActiveGame(RiotDiagnosticsService.IsActiveGameMatchRunning()))
        {
            if (!_pendingWatchdogRecoveryAfterGame)
            {
                _pendingWatchdogRecoveryAfterGame = true;
                AppendLog(Loc.T("[Watchdog] Обнаружен активный игровой матч (LoL/Valorant/Fortnite) — смена стратегии и переподбор отложены до завершения игры."));
                Notify?.Invoke("GXBRIEL_ZAPRET", Loc.T("Идёт игровой матч — автопереключение обхода отложено до окончания игры."));
            }
            return;
        }

        _pendingWatchdogRecoveryAfterGame = false;
        var currentFp = (RunningPreset ?? _engine.ActivePreset)?.Fingerprint;
        string networkKey = (NetworkFingerprint.Current() ?? "default") + "|" + ActiveAutoScope;
        if (!string.IsNullOrWhiteSpace(currentFp))
            _watchdogFailedStrategies[networkKey + "|" + currentFp] = DateTime.UtcNow;

        foreach (var expired in _watchdogFailedStrategies
                     .Where(x => DateTime.UtcNow - x.Value >= WatchdogStrategyCooldown)
                     .Select(x => x.Key).ToList())
            _watchdogFailedStrategies.Remove(expired);

        var failedFingerprints = _watchdogFailedStrategies.Keys
            .Where(k => k.StartsWith(networkKey + "|", StringComparison.OrdinalIgnoreCase))
            .Select(k => k[(networkKey.Length + 1)..])
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var nextWork = SelectWatchdogFallback(_presets.ReferencePresets, ActiveProbeTargets, currentFp, failedFingerprints, ActiveAutoScope);

        if (nextWork is not null)
        {
            SelectedPreset = Presets.FirstOrDefault(p => p.Fingerprint == nextWork.Fingerprint) ?? nextWork;
            AppendLog(Loc.T("[Watchdog] Переключение на рабочий пресет без изменения WORK-пула: «{0}»…", nextWork.Name));
            if (CanApplyStrategy && Settings.AutoHeal) await ApplyStrategyAsync();
        }
        else if (ShouldTriggerAutoRescan(Settings.AutoHeal, NetworkInterface.GetIsNetworkAvailable(), DateTime.UtcNow, _lastWatchdogAutoScanUtc, WatchdogAutoRescanCooldown))
        {
            _lastWatchdogAutoScanUtc = DateTime.UtcNow;
            AppendLog(Loc.T("[Watchdog] Других WORK-стратегий не осталось. Запускаю автоматический быстрый подбор рабочей стратегии для текущей сети…"));
            Notify?.Invoke("GXBRIEL_ZAPRET", Loc.T("Связь на текущих стратегиях просела — запускаю автоматический подбор новой…"));
            await RunFullScanAsync(stopOnFirstPerfect: true);
        }
        else
        {
            AppendLog(Loc.T("[Watchdog] Других непроверенных WORK-стратегий нет. Ротация приостановлена для исключения цикла; проваленные варианты можно проверить снова после 10 минут. Проверенный WORK-пул не изменён."));
            SetAutoStatus(Loc.T("Все альтернативы временно проверены. Если связь не восстановилась, запустите быстрый подбор вручную."));
        }
    }

    internal static bool ShouldDeferWatchdogForActiveGame(bool isActiveGameRunning) => isActiveGameRunning;

    internal static bool ShouldTriggerAutoRescan(
        bool autoHeal,
        bool networkOnline,
        DateTime nowUtc,
        DateTime lastAutoScanUtc,
        TimeSpan cooldown) =>
        autoHeal && networkOnline && (nowUtc - lastAutoScanUtc) >= cooldown;

    internal static List<Preset> BuildFastPickOrder(IReadOnlyList<Preset> candidates, IReadOnlyList<string> targets)
    {
        var priorityIds = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["GX-B01"] = 1,
            ["GX-C16"] = 2,
            ["GX-C15"] = 3,
            ["GX-B04"] = 4,
            ["GX-B03"] = 5,
            ["GX-B05"] = 6,
            ["GX-B06"] = 7,
            ["GX-B02"] = 8
        };

        return candidates
            .Select((preset, index) => (
                preset,
                index,
                isWork: preset.IsWorkFor(targets) ? 0 : 1,
                tier: preset.ReferenceId is { } id && priorityIds.TryGetValue(id, out int rank) ? rank : 100))
            .OrderBy(x => x.isWork)
            .ThenBy(x => x.tier)
            .ThenBy(x => x.index)
            .Select(x => x.preset)
            .ToList();
    }

    internal static Preset? SelectWatchdogFallback(
        IEnumerable<Preset> candidates,
        IReadOnlyList<string> targets,
        string? currentFingerprint,
        ISet<string> recentlyFailedFingerprints,
        AutoScope scope = AutoScope.Both)
    {
        var refOrder = ReferenceStrategyCatalog.All
            .Select((r, idx) => (r.Id, Index: idx))
            .ToDictionary(x => x.Id, x => x.Index, StringComparer.OrdinalIgnoreCase);

        return candidates
            .Where(p => p.IsWorkFor(targets) &&
                        !string.Equals(p.Fingerprint, currentFingerprint, StringComparison.OrdinalIgnoreCase) &&
                        !recentlyFailedFingerprints.Contains(p.Fingerprint))
            .OrderByDescending(FinalistStabilityService.StabilityRatio)
            .ThenByDescending(p => p.SuccessfulRepeats >= 2 ? 1 : 0)
            .ThenBy(p => p.LatencyMs > 0 ? p.LatencyMs : long.MaxValue)
            .ThenByDescending(p => scope != AutoScope.Discord ? p.MedianVideoMbps ?? p.VerifiedVideoMbps ?? -1 : 0)
            .ThenBy(p => p.ReferenceId != null && refOrder.TryGetValue(p.ReferenceId, out int idx) ? idx : 999)
            .FirstOrDefault();
    }
}
