using System.Collections.ObjectModel;
using System.Windows;
using GxbrielZapret.Mvvm;
using GxbrielZapret.Services.Platform;

namespace GxbrielZapret.ViewModels;

public sealed partial class MainViewModel
{
    private AntigravityDoctorReport? _antigravityHealthReport;
    private string _antigravityHealthSummary = "Health Check ещё не запускался. Ответ модели не проверен.";
    public ObservableCollection<DoctorStepResult> AntigravityHealthSteps { get; } = [];
    public string AntigravityHealthSummary { get => _antigravityHealthSummary; private set => SetField(ref _antigravityHealthSummary, value); }
    public bool HasAntigravityHealthReport => _antigravityHealthReport is not null;
    public RelayCommand RunAntigravityHealthCheckCommand { get; private set; } = null!;
    public RelayCommand CopyAntigravityHealthReportCommand { get; private set; } = null!;

    private void InitializeAntigravityHealthCommands()
    {
        RunAntigravityHealthCheckCommand = new RelayCommand(async _ => await RunAntigravityHealthCheckAsync(), _ => CanRunPatcher);
        CopyAntigravityHealthReportCommand = new RelayCommand(_ => CopyAntigravityHealthReport(), _ => _antigravityHealthReport is not null);
    }

    private async Task RunAntigravityHealthCheckAsync()
    {
        if (!CanRunPatcher) return;
        IsPatcherBusy = true;
        _patcherCts = new CancellationTokenSource();
        string? root = string.IsNullOrWhiteSpace(PatcherInstallRoot) ? null : PatcherInstallRoot;
        try
        {
            _antigravityHealthReport = null;
            OnPropertyChanged(nameof(HasAntigravityHealthReport));
            CopyAntigravityHealthReportCommand.RaiseCanExecuteChanged();
            AntigravityHealthSummary = "Проверяю установку, сеть и свежие данные официального клиента…";
            AntigravityHealthSteps.Clear();
            var proxy = PatcherDirectConnection ? null : AntigravityProxy.Read();
            var report = await AntigravityDoctorService.RunAsync(root, proxy, _patcherCts.Token);
            if (_isShuttingDown) return;
            _antigravityHealthReport = report;
            foreach (var step in report.Steps) AntigravityHealthSteps.Add(step);
            OnPropertyChanged(nameof(HasAntigravityHealthReport));
            CopyAntigravityHealthReportCommand.RaiseCanExecuteChanged();
            AntigravityHealthSummary = $"Проверено {report.TimestampUtc.ToLocalTime():HH:mm:ss}. Модель: {(report.ModelVerified ? "VERIFIED" : "NOT_TESTED")}. Статус транспорта не подтверждает доступ аккаунта.";
        }
        catch (OperationCanceledException)
        {
            AntigravityHealthSummary = "Проверка отменена. Незавершённые этапы не считаются успешными.";
        }
        catch (Exception)
        {
            AntigravityHealthSummary = "Health Check завершился с ошибкой. Повторите проверку; недоступные этапы не считаются успешными.";
        }
        finally
        {
            _patcherCts.Dispose();
            _patcherCts = null;
            IsPatcherBusy = false;
        }
    }

    private void CopyAntigravityHealthReport()
    {
        if (_antigravityHealthReport is null) return;
        try
        {
            Clipboard.SetText(_antigravityHealthReport.ExportRedactedSummary());
            PatcherStatusMessage = "Обезличенный Antigravity Health Check скопирован.";
        }
        catch { PatcherStatusMessage = "Не удалось скопировать отчёт. Настройки и данные Antigravity не изменены."; }
    }
}
