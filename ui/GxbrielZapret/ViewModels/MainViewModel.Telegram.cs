using System.Diagnostics;
using System.Windows;
using GxbrielZapret.Localization;
using GxbrielZapret.Models;
using GxbrielZapret.Services.Telegram;

namespace GxbrielZapret.ViewModels;

/// <summary>
/// Built-in Telegram MTProto proxy (native tg-ws-proxy).
/// </summary>
public sealed partial class MainViewModel
{
    // ---- built-in Telegram proxy (native tg-ws-proxy) ----------------------

    /// <summary>True while the local MTProto→WebSocket proxy is listening.</summary>
    public bool IsTelegramProxyRunning => _tgProxy.IsRunning;

    public bool IsTelegramProxyEnabled
    {
        get => _tgProxy.IsRunning;
        set
        {
            if (value == _tgProxy.IsRunning) return;
            if (value) StartTelegramProxy();
            else StopTelegramProxy();
        }
    }

    public string TelegramProxyEndpoint => $"{_tgProxy.Host}:{_tgProxy.Port}";
    public string TelegramProxySecret => _tgProxy.SecretHex;
    public string TelegramProxyLink => _tgProxy.ProxyLink;

    private string _telegramProxyStatus = Loc.T("Выключено. Нажмите «Включить», затем «Открыть в Telegram».");
    public string TelegramProxyStatus { get => _telegramProxyStatus; private set => SetField(ref _telegramProxyStatus, value); }

    public string TelegramProxyButtonText => _tgProxy.IsRunning ? Loc.T("Остановить") : Loc.T("Включить");

    public void StartTelegramProxy(bool autoOpenClient = true)
    {
        Settings.DesiredTelegramEnabled = true;
        _tgProxy.Configure(Settings.TgProxyPort, Settings.TgProxySecret);
        if (_tgProxy.Start())
        {
            Settings.TelegramActual = "RUNNING";
            if (string.IsNullOrEmpty(Settings.TgProxySecret))
            {
                Settings.TgProxySecret = _tgProxy.SecretHex;
            }
            _settingsSvc.Save();

            string link = _tgProxy.ProxyLink;
            if (autoOpenClient && !string.Equals(Settings.TelegramLastOpenedLink, link, StringComparison.Ordinal))
            {
                try
                {
                    OpenUrl(link);
                    Settings.TelegramLastOpenedLink = link;
                    _settingsSvc.Save();
                }
                catch { }
            }
        }
        else
        {
            Settings.TelegramActual = "ERROR";
            _settingsSvc.Save();
        }
        RefreshTelegramProxyStatus();
    }

    public void StopTelegramProxy()
    {
        Settings.DesiredTelegramEnabled = false;
        Settings.TelegramActual = "STOPPED";
        _settingsSvc.Save();
        _tgProxy.Stop();
        RefreshTelegramProxyStatus();
    }

    public void ToggleTelegramProxy()
    {
        if (_tgProxy.IsRunning)
        {
            StopTelegramProxy();
        }
        else
        {
            StartTelegramProxy();
        }
    }

    public int TelegramProxyPort
    {
        get => Settings.TgProxyPort;
        set
        {
            if (value is < 1 or > 65535 || Settings.TgProxyPort == value) return;
            Settings.TgProxyPort = value;
            _settingsSvc.Save();
            OnPropertyChanged();
            _tgProxy.Configure(value, Settings.TgProxySecret);
            OnPropertyChanged(nameof(TelegramProxyEndpoint));
            OnPropertyChanged(nameof(TelegramProxyLink));
        }
    }

    /// <summary>Whether to auto-start the built-in Telegram proxy on app launch.</summary>
    public bool TelegramProxyAutostart
    {
        get => Settings.TgProxyAutostart;
        set
        {
            if (Settings.TgProxyAutostart == value) return;
            Settings.TgProxyAutostart = value;
            _settingsSvc.Save();
            OnPropertyChanged();
        }
    }

    public bool IsTelegramProxyReconfigureRequired => _tgProxy.IsReconfigureRequired;

    public string TelegramProxyActionText => _tgProxy.IsReconfigureRequired
        ? Loc.T("Обновить Telegram")
        : Loc.T("Открыть в Telegram");

    public void RefreshTelegramProxyStatus()
    {
        if (!_tgProxy.IsRunning)
        {
            TelegramProxyStatus = _tgProxy.StartError ?? Loc.T("Выключено. Нажмите «Включить», затем «Открыть в Telegram».");
        }
        else if (_tgProxy.IsReconfigureRequired)
        {
            TelegramProxyStatus = Loc.T("Порт прокси изменён (предыдущий занят). Нажмите «Обновить Telegram», чтобы применить настройки.");
        }
        else
        {
            bool hasFreshVerifiedTraffic = _tgProxy.HasFreshRelayedTraffic(isMedia: false) ||
                _tgProxy.HasFreshRelayedTraffic(isMedia: true);
            bool allDead = _tgProxy.Routes.IsLaneExhausted(isMedia: false);

            if (allDead)
            {
                TelegramProxyStatus = Loc.T("Ошибка: нет доступных upstream-маршрутов Telegram.");
            }
            else if (hasFreshVerifiedTraffic)
            {
                TelegramProxyStatus = Loc.T("Прокси Telegram активен (upstream подтверждён).");
            }
            else
            {
                TelegramProxyStatus = TelegramProxyService.IsTelegramDesktopRunning()
                    ? Loc.T("Прокси запущен локально. Telegram открыт — нажмите «Открыть в Telegram» при первой настройке или отправьте сообщение.")
                    : Loc.T("Прокси запущен локально. Ожидание трафика или проверки Telegram…");
            }
        }

        OnPropertyChanged(nameof(IsTelegramProxyRunning));
        OnPropertyChanged(nameof(IsTelegramProxyEnabled));
        OnPropertyChanged(nameof(TelegramProxyButtonText));
        OnPropertyChanged(nameof(IsTelegramProxyReconfigureRequired));
        OnPropertyChanged(nameof(TelegramProxyActionText));
        OnPropertyChanged(nameof(TelegramProxyEndpoint));
        OnPropertyChanged(nameof(TelegramProxyPort));
        OnPropertyChanged(nameof(TelegramProxySecret));
        OnPropertyChanged(nameof(TelegramProxyLink));
        OnPropertyChanged(nameof(TelegramProxyLatencyText));
        OnPropertyChanged(nameof(TelegramProxyLaneSummary));
        OnPropertyChanged(nameof(TelegramReachabilityStatus));
        OnPropertyChanged(nameof(TelegramReachabilityText));
        OnPropertyChanged(nameof(TelegramDashboardStatus));
        OnPropertyChanged(nameof(TelegramChatStatus));
        OnPropertyChanged(nameof(TelegramServiceDashboardText));
        OnPropertyChanged(nameof(TelegramDashboardResult));
        OnPropertyChanged(nameof(TelegramChatChannelText));
        OnPropertyChanged(nameof(TelegramMediaStatus));
        OnPropertyChanged(nameof(TelegramMediaChannelText));
    }

    private (bool hasFreshTraffic, bool allDead) EvaluateTelegramHealth()
    {
        if (!_tgProxy.IsRunning) return (false, false);
        bool hasFreshVerifiedTraffic = _tgProxy.HasFreshRelayedTraffic(isMedia: false) ||
            _tgProxy.HasFreshRelayedTraffic(isMedia: true);
        bool allDead = _tgProxy.Routes.IsLaneExhausted(isMedia: false);
        return (hasFreshVerifiedTraffic, allDead);
    }

    public DiagStatus TelegramReachabilityStatus
    {
        get
        {
            if (!_tgProxy.IsRunning)
                return string.IsNullOrEmpty(_tgProxy.StartError) ? DiagStatus.Pending : DiagStatus.Fail;
            var (hasFresh, allDead) = EvaluateTelegramHealth();
            if (allDead) return DiagStatus.Fail;
            if (hasFresh) return DiagStatus.Ok;
            return DiagStatus.Running;
        }
    }

    public string TelegramReachabilityText => TelegramReachabilityStatus switch
    {
        DiagStatus.Ok => Loc.T("Подтверждён"),
        DiagStatus.Fail => Loc.T("Ошибка"),
        DiagStatus.Running => Loc.T("Ожидание"),
        _ => Loc.T("Выключен")
    };

    public DiagStatus TelegramChatStatus
    {
        get
        {
            if (!_tgProxy.IsRunning) return string.IsNullOrEmpty(_tgProxy.StartError) ? DiagStatus.Pending : DiagStatus.Fail;
            if (IsLastTelegramReportFresh() && _lastTelegramReport is { Steps.Count: > 0 })
            {
                var chatSteps = _lastTelegramReport.Steps.Where(s => s.Lane == "chat").ToList();
                if (chatSteps.Count > 0)
                    return chatSteps.Any(s => s.MtProtoResPqOk) ? DiagStatus.Ok : DiagStatus.Fail;
            }
            bool allDead = _tgProxy.Routes.IsLaneExhausted(isMedia: false);
            return allDead ? DiagStatus.Fail : _tgProxy.HasFreshRelayedTraffic(isMedia: false) ? DiagStatus.Ok : DiagStatus.Running;
        }
    }

    public string TelegramChatChannelText => TelegramChatStatus switch
    {
        DiagStatus.Ok => Loc.T("Работает"),
        DiagStatus.Fail => Loc.T("Нет пути"),
        DiagStatus.Running => Loc.T("Отправьте сообщение"),
        _ => Loc.T("Остановлен")
    };

    public DiagStatus TelegramMediaStatus
    {
        get
        {
            if (!_tgProxy.IsRunning) return string.IsNullOrEmpty(_tgProxy.StartError) ? DiagStatus.Pending : DiagStatus.Fail;
            if (IsLastTelegramReportFresh() && _lastTelegramReport is { Steps.Count: > 0 })
            {
                var mediaSteps = _lastTelegramReport.Steps.Where(s => s.Lane == "media").ToList();
                if (mediaSteps.Count > 0)
                    return mediaSteps.Any(s => s.MtProtoResPqOk) ? DiagStatus.Ok : DiagStatus.Fail;
            }
            bool allDead = _tgProxy.Routes.IsLaneExhausted(isMedia: true);
            return allDead ? DiagStatus.Fail : _tgProxy.HasFreshRelayedTraffic(isMedia: true) ? DiagStatus.Ok : DiagStatus.Running;
        }
    }

    public string TelegramMediaChannelText => TelegramMediaStatus switch
    {
        DiagStatus.Ok => Loc.T("Работает"),
        DiagStatus.Fail => Loc.T("Нет пути"),
        DiagStatus.Running => Loc.T("Откройте фото или видео"),
        _ => Loc.T("Остановлен")
    };

    public string TelegramProxyLatencyText
    {
        get
        {
            if (!_tgProxy.IsRunning) return "—";
            var routes = _tgProxy.Routes.GetAllRoutes();
            var successfulRoutes = routes.Where(r => r.IsVerified && r.LatencyMs > 0).ToList();
            if (successfulRoutes.Count == 0) return "—";
            var minLat = successfulRoutes.Select(r => r.LatencyMs).Min();
            return $"{minLat} ms";
        }
    }

    public string TelegramProxyLaneSummary => _tgProxy.IsRunning
        ? Loc.T("Чаты и медиа через WSS · звонки MTProto не поддерживает (ограничение Telegram)")
        : Loc.T("MTProto-over-WSS туннель (чаты и медиа; звонки не поддерживаются Telegram)");

    private void OnTelegramProxyStateChanged()
    {
        // Persist the auto-generated secret the first time so the tg:// link stays stable across runs.
        if (string.IsNullOrEmpty(Settings.TgProxySecret))
        {
            Settings.TgProxySecret = _tgProxy.SecretHex;
            _settingsSvc.Save();
        }

        // Sticky port persistence: if proxy bound to a different fallback port, save it so subsequent launches use this port
        if (_tgProxy.IsRunning && Settings.TgProxyPort != _tgProxy.Port)
        {
            Settings.TgProxyPort = _tgProxy.Port;
            _settingsSvc.Save();
        }

        if (!_tgProxy.IsRunning)
        {
            if (!string.IsNullOrEmpty(_tgProxy.StartError))
            {
                Settings.TelegramActual = "ERROR";
            }
            else if (Settings.TelegramActual == "RUNNING")
            {
                Settings.TelegramActual = "STOPPED";
            }
            _settingsSvc.Save();
        }

        RefreshTelegramProxyStatus();
        OnPropertyChanged(nameof(IsTelegramProxyRunning));
        OnPropertyChanged(nameof(HeroButtonText));
        RaiseCommandStates();
        SimpleStatus = !_tgProxy.IsRunning
            ? Loc.T("Прокси Telegram остановлен.")
            : _tgProxy.HealthState == TelegramProxyHealthState.BridgeVerified
                ? Loc.T("Прокси Telegram активен (трафик подтверждён).")
                : Loc.T("Прокси Telegram слушает локально (ожидание трафика…).");
    }

    public IReadOnlyCollection<RouteItem> TelegramRoutes => _tgProxy.Routes.GetAllRoutes();
    public int TelegramRouteSwitchCount => _tgProxy.Routes.RouteSwitchCount;

    private bool _isCheckingTgProxy;

    /// <summary>True while the Telegram-proxy self-test runs (disables its button, swaps its label).</summary>
    public bool IsCheckingTelegramProxy
    {
        get => _isCheckingTgProxy;
        private set
        {
            if (!SetField(ref _isCheckingTgProxy, value)) return;
            OnPropertyChanged(nameof(CheckTelegramProxyButtonText));
            CheckTelegramProxyCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>Label for the Telegram self-test button.</summary>
    public string CheckTelegramProxyButtonText => _isCheckingTgProxy ? Loc.T("Проверяю…") : Loc.T("Проверить соединение");

    private TelegramDiagnosticsReport? _lastTelegramReport;
    private string? _lastTelegramDiagnostics;
    public string? LastTelegramDiagnostics
    {
        get => _lastTelegramDiagnostics;
        private set
        {
            if (SetField(ref _lastTelegramDiagnostics, value))
            {
                OnPropertyChanged(nameof(HasTelegramDiagnostics));
                CopyTelegramDiagnosticsCommand?.RaiseCanExecuteChanged();
            }
        }
    }

    public bool HasTelegramDiagnostics => !string.IsNullOrWhiteSpace(_lastTelegramDiagnostics);

    private bool IsLastTelegramReportFresh()
    {
        if (_lastTelegramReport is not { } report) return false;
        var age = DateTime.UtcNow - report.TimestampUtc;
        return age >= TimeSpan.Zero && age < TimeSpan.FromMinutes(15);
    }

    public void CopyTelegramDiagnostics()
    {
        if (string.IsNullOrWhiteSpace(LastTelegramDiagnostics)) return;
        CopyToClipboard(LastTelegramDiagnostics);
        SimpleStatus = Loc.T("Диагностический отчёт Telegram скопирован.");
    }

    /// <summary>Run the built-in proxy's upstream self-test and show the verdict on the card; the
    /// step-by-step details go to the journal. Independent of the winws2 engine and needs no admin.</summary>
    private async Task CheckTelegramProxyAsync()
    {
        IsCheckingTelegramProxy = true;
        TelegramProxyStatus = Loc.T("Проверяю соединение с Telegram…");
        try
        {
            var report = await _tgProxy.DetailedDiagnosticCheckAsync();
            _lastTelegramReport = report;
            RefreshServiceCheckTimes();
            LastTelegramDiagnostics = report.ToSafeDiagnosticText();
            TelegramProxyStatus = report.Summary;
            _tgProxy.RaiseLogLine(Loc.T("[tg-proxy] Результаты проверки:\n{0}", LastTelegramDiagnostics));
        }
        catch (Exception ex)
        {
            TelegramProxyStatus = Loc.T("Проверка не удалась: ") + ex.Message;
        }
        finally
        {
            IsCheckingTelegramProxy = false;
            OnPropertyChanged(nameof(TelegramReachabilityStatus));
            OnPropertyChanged(nameof(TelegramReachabilityText));
            OnPropertyChanged(nameof(TelegramChatStatus));
            OnPropertyChanged(nameof(TelegramServiceDashboardText));
            OnPropertyChanged(nameof(TelegramDashboardResult));
            OnPropertyChanged(nameof(TelegramChatChannelText));
            OnPropertyChanged(nameof(TelegramMediaStatus));
            OnPropertyChanged(nameof(TelegramMediaChannelText));
        }
    }

    private void CopyToClipboard(string text)
    {
        try
        {
            Clipboard.SetText(text);
            SimpleStatus = Loc.T("Ссылка на прокси скопирована.");
            Notify?.Invoke("GXBRIEL_ZAPRET", Loc.T("Ссылка на Telegram-прокси скопирована в буфер обмена."));
        }
        catch { /* clipboard busy — ignore */ }
    }
}
