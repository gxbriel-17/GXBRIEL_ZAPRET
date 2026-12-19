using GxbrielZapret.Models;
using System.Windows.Threading;
using GxbrielZapret.Services.Strategies;

namespace GxbrielZapret.ViewModels;

public sealed partial class MainViewModel
{
    private DispatcherTimer? _scheduledDiagnosticsTimer;
    private CancellationTokenSource? _scheduledDiagnosticsCts;
    private bool _scheduledDiagnosticsRunning;

    public bool ScheduledDiagnosticsEnabled
    {
        get => Settings.ScheduledDiagnosticsEnabled;
        set
        {
            if (Settings.ScheduledDiagnosticsEnabled == value) return;
            Settings.ScheduledDiagnosticsEnabled = value;
            _settingsSvc.Save();
            OnPropertyChanged();
            ConfigureScheduledDiagnostics();
        }
    }

    private void ConfigureScheduledDiagnostics()
    {
        StopScheduledDiagnostics();
        if (!Settings.ScheduledDiagnosticsEnabled || _isShuttingDown) return;
        _scheduledDiagnosticsCts = new CancellationTokenSource();
        _scheduledDiagnosticsTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(30) };
        _scheduledDiagnosticsTimer.Tick += OnScheduledDiagnosticsTick;
        _scheduledDiagnosticsTimer.Start();
    }

    private void StopScheduledDiagnostics()
    {
        if (_scheduledDiagnosticsTimer is not null)
        {
            _scheduledDiagnosticsTimer.Stop();
            _scheduledDiagnosticsTimer.Tick -= OnScheduledDiagnosticsTick;
            _scheduledDiagnosticsTimer = null;
        }
        _scheduledDiagnosticsCts?.Cancel();
        _scheduledDiagnosticsCts?.Dispose();
        _scheduledDiagnosticsCts = null;
    }

    internal static bool CanRunScheduledDiagnostics(bool enabled, bool running, bool busy, bool shuttingDown) =>
        enabled && running && !busy && !shuttingDown;

    private async void OnScheduledDiagnosticsTick(object? sender, EventArgs args)
    {
        if (_scheduledDiagnosticsCts is null || !CanRunScheduledDiagnostics(Settings.ScheduledDiagnosticsEnabled,
            IsRunning, _scheduledDiagnosticsRunning || IsAutoRunning || IsTestingSelectedPreset || IsTransitioning, _isShuttingDown)) return;

        var token = _scheduledDiagnosticsCts.Token;
        var selected = Settings.SelectedServices.ToServiceList();
        if (selected.Count == 0) return;
        _scheduledDiagnosticsRunning = true;
        try
        {
            var runner = new SelectedServiceProbeRunner(_tgProxy);
            var result = await runner.AssessCandidateAsync("running", selected, token);
            token.ThrowIfCancellationRequested();
            if (IsRunning)
                AppendLog("[Scheduled diagnostics] " + string.Join("; ", result.Services.Select(
                    pair => $"{pair.Key}: {string.Join(", ", pair.Value.Select(e => e.Status))}")));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { if (!token.IsCancellationRequested) AppendLog("[Scheduled diagnostics] " + ex.Message); }
        finally { _scheduledDiagnosticsRunning = false; }
    }
}

