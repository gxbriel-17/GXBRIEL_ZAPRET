using System.Net.NetworkInformation;
using System.Windows;
using Microsoft.Win32;
using GxbrielZapret.Localization;
using GxbrielZapret.Models;
using GxbrielZapret.Services.Engine;
using GxbrielZapret.Services.Network;

namespace GxbrielZapret.ViewModels;

public sealed partial class MainViewModel
{
    private Preset? _crashedPreset;
    private string? _crashedHostlist;
    private CancellationTokenSource? _networkRecoveryCts;
    private readonly object _networkRecoveryLock = new();
    public bool HasUnsavedSettings => _settingsSvc.LastSaveError is not null;
    public string? SettingsSaveError => _settingsSvc.LastSaveError;
    public bool IsRecoveringEngine => _unexpectedRecovery.IsRecovering;

    private void OnNetworkAddressChanged(object? sender, EventArgs e)
    {
        if (_isShuttingDown) return;
        ScheduleEnvironmentRecovery(resumedFromSleep: false);
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (_isShuttingDown || e.Mode != PowerModes.Resume) return;
        ScheduleEnvironmentRecovery(resumedFromSleep: true);
    }

    private void ScheduleEnvironmentRecovery(bool resumedFromSleep)
    {
        CancellationToken token;
        lock (_networkRecoveryLock)
        {
            if (_isShuttingDown) return;
            _networkRecoveryCts?.Cancel();
            _networkRecoveryCts?.Dispose();
            _networkRecoveryCts = new CancellationTokenSource();
            token = _networkRecoveryCts.Token;
        }
        _ = RunDebouncedEnvironmentRecoveryAsync(resumedFromSleep, token);
    }

    private async Task RunDebouncedEnvironmentRecoveryAsync(bool resumedFromSleep, CancellationToken ct)
    {
        try
        {
            await Task.Delay(resumedFromSleep ? 4000 : 3500, ct).ConfigureAwait(false);
            if (_isShuttingDown || IsInitializing || IsAutoSelecting || IsTestingSelectedPreset || IsTransitioning)
                return;

            string? newFp = await Task.Run(NetworkFingerprint.Current, ct).ConfigureAwait(false);
            OnUi(() => _ = HandleEnvironmentTransitionOnUiAsync(newFp, resumedFromSleep));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch
        {
        }
    }

    private async Task HandleEnvironmentTransitionOnUiAsync(string? newFp, bool resumedFromSleep)
    {
        if (_isShuttingDown || IsInitializing || IsAutoSelecting || IsTestingSelectedPreset || IsTransitioning)
            return;

        bool networkChanged = !string.IsNullOrWhiteSpace(newFp) &&
            !string.Equals(newFp, _presets.CurrentNetworkFingerprint, StringComparison.OrdinalIgnoreCase);

        if (networkChanged || resumedFromSleep)
        {
            OnPropertyChanged(nameof(ConfiguredDnsText));
            RecordDashboardEvent(Loc.T(resumedFromSleep ? "Система вышла из сна" : "Сеть изменилась"));
            _tgProxy.InvalidateNetworkEvidence();
            _lastTelegramReport = null;
            LastTelegramDiagnostics = null;
            OnPropertyChanged(nameof(TelegramChatStatus));
            OnPropertyChanged(nameof(TelegramServiceDashboardText));
            OnPropertyChanged(nameof(TelegramDashboardResult));
            OnPropertyChanged(nameof(TelegramMediaStatus));
            OnPropertyChanged(nameof(TelegramReachabilityStatus));
        }

        if (networkChanged)
        {
            _watchdogFailedStrategies.Clear();
            ReloadPresets(newFp);
            AppendLog(Loc.T("[Сеть] Обнаружена смена подключения. Оценки стратегий обновлены для текущей сети."));
        }

        if (resumedFromSleep && Settings.DesiredBypassEnabled && Settings.AutoHeal && !IsRunning && CanStart)
        {
            AppendLog(Loc.T("[Сеть] Windows вышел из сна — восстанавливаю обход…"));
            await StartAsync();
            return;
        }

        if (IsRunning && (networkChanged || resumedFromSleep))
        {
            _healthMonitor.Reset();
            if (Settings.AutoHeal)
                _healthMonitor.StartWatchdog(ActiveAutoScope);
            _ = _healthMonitor.ProbeAllAsync(CancellationToken.None, ActiveAutoScope);
        }
    }

    private void OnUnexpectedRecoveryStateChanged()
    {
        OnPropertyChanged(nameof(IsRecoveringEngine));
        OnPropertyChanged(nameof(CanStart));
        OnPropertyChanged(nameof(CanStop));
        OnPropertyChanged(nameof(HeroButtonText));
        OnPropertyChanged(nameof(HeroSubtitleText));
        OnPropertyChanged(nameof(ActiveStrategySimpleSubtitle));
        OnPropertyChanged(nameof(StrategyCardBadgeText));
        RaiseCommandStates();
    }

    private void OnSettingsSaveStatusChanged()
    {
        OnPropertyChanged(nameof(HasUnsavedSettings));
        OnPropertyChanged(nameof(SettingsSaveError));
        RetrySaveSettingsCommand.RaiseCanExecuteChanged();
    }

    private Task<bool> RecoverCrashedEngineOnUiAsync(CancellationToken ct)
    {
        if (Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
            return dispatcher.InvokeAsync(() => RecoverCrashedEngineAsync(ct)).Task.Unwrap();
        return RecoverCrashedEngineAsync(ct);
    }

    private async Task<bool> RecoverCrashedEngineAsync(CancellationToken ct)
    {
        await _engineTransitionGate.WaitAsync(ct);
        try
        {
            ct.ThrowIfCancellationRequested();
            if (_isShuttingDown || !Settings.AutoHeal || !Settings.DesiredBypassEnabled ||
                IsAutoSelecting || IsTestingSelectedPreset) return false;
            if (_engine.IsRunning) return true;
            var preset = _crashedPreset ?? Presets.FirstOrDefault(p => p.Name == Settings.ActivePresetId);
            if (preset is null) return false;

            AppendLog(Loc.T("Движок завершился неожиданно. Восстанавливаю стратегию «{0}»…", Loc.T(preset.Name)));
            State = EngineState.Starting;
            await Task.Run(() => _engine.Start(preset, _crashedHostlist), ct);
            // A manual stop received during a blocking native launch still takes precedence.
            if (_isShuttingDown || !Settings.DesiredBypassEnabled)
                await Task.Run(() => _engine.Stop());
            State = _engine.State;
            if (!_engine.IsRunning) return false;
            RunningPreset = preset;
            UpdateMonitor();
            _ = _healthMonitor.ProbeAllAsync(CancellationToken.None, ActiveAutoScope);
            Notify?.Invoke("GXBRIEL_ZAPRET", Loc.T("Движок восстановлен после сбоя."));
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            AppendLog(Loc.T("Ошибка автоматического восстановления: {0}", ex.Message));
            return false;
        }
        finally
        {
            State = _engine.State;
            _engineTransitionGate.Release();
            RaiseCommandStates();
        }
    }
}
