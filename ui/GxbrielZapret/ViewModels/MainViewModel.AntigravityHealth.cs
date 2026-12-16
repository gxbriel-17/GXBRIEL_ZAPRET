using System.Collections.ObjectModel;
using System.Windows;
using GxbrielZapret.Mvvm;
using GxbrielZapret.Services.Platform;

namespace GxbrielZapret.ViewModels;

public sealed partial class MainViewModel
{
    private AntigravityDoctorReport? _antigravityHealthReport;
    private string _antigravityHealthSummary = "Health Check ещё не запускался. Ответ модели не проверен.";
    private string _antigravityEligibilitySummary = "Состояние доступа аккаунта ещё не проверялось.";
    public ObservableCollection<DoctorStepResult> AntigravityHealthSteps { get; } = [];
    public string AntigravityHealthSummary { get => _antigravityHealthSummary; private set => SetField(ref _antigravityHealthSummary, value); }
    public string AntigravityEligibilitySummary { get => _antigravityEligibilitySummary; private set => SetField(ref _antigravityEligibilitySummary, value); }
    public bool HasAntigravityHealthReport => _antigravityHealthReport is not null;
    public RelayCommand RunAntigravityHealthCheckCommand { get; private set; } = null!;
    public RelayCommand CopyAntigravityHealthReportCommand { get; private set; } = null!;

    private void InitializeAntigravityHealthCommands()
    {
        RunAntigravityHealthCheckCommand = new RelayCommand(async _ => await RunAntigravityHealthCheckAsync(), _ => CanRunPatcher);
        CopyAntigravityHealthReportCommand = new RelayCommand(_ => CopyAntigravityHealthReport(), _ => _antigravityHealthReport is not null);
    }

    internal Task RunAntigravityVisualHealthAsync() => RunAntigravityHealthCheckAsync();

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
            AntigravityEligibilitySummary = "Проверяю свежие данные официального клиента…";
            AntigravityHealthSteps.Clear();
            var proxy = PatcherDirectConnection ? null : AntigravityProxy.Read();
            var report = await AntigravityDoctorService.RunAsync(root, proxy, _patcherCts.Token);
            if (_isShuttingDown) return;
            _antigravityHealthReport = report;
            foreach (var step in report.Steps) AntigravityHealthSteps.Add(step);
            AntigravityEligibilitySummary = FormatEligibilitySummary(report.Eligibility);
            OnPropertyChanged(nameof(HasAntigravityHealthReport));
            CopyAntigravityHealthReportCommand.RaiseCanExecuteChanged();
            AntigravityHealthSummary = $"Проверено {report.TimestampUtc.ToLocalTime():HH:mm:ss}. Модель: {(report.ModelVerified ? "VERIFIED" : "NOT_TESTED")}. Статус транспорта не подтверждает доступ аккаунта.";
        }
        catch (OperationCanceledException)
        {
            AntigravityHealthSummary = "Проверка отменена. Незавершённые этапы не считаются успешными.";
            AntigravityEligibilitySummary = "Проверка отменена; состояние доступа аккаунта не изменено и не подтверждено.";
        }
        catch (Exception)
        {
            AntigravityHealthSummary = "Health Check завершился с ошибкой. Повторите проверку; недоступные этапы не считаются успешными.";
            AntigravityEligibilitySummary = "Не удалось проверить официальные данные о доступе аккаунта.";
        }
        finally
        {
            _patcherCts.Dispose();
            _patcherCts = null;
            IsPatcherBusy = false;
        }
    }

    private static string FormatEligibilitySummary(EligibilityEvidence? evidence)
    {
        if (evidence is null || !evidence.IsFresh || evidence.Category == EligibilityCategory.NotTested)
            return "Официальные данные о доступе аккаунта не проверены: свежая запись клиента недоступна.";

        return evidence.Category switch
        {
            EligibilityCategory.RegionNotSupported => "Официальный клиент сообщает, что сервис сейчас недоступен в этом регионе. Это решение сервиса; сетевой маршрут и ответ модели проверяются отдельно.",
            EligibilityCategory.AccountIneligible => "Официальный клиент зафиксировал ACCOUNT_INELIGIBLE. Конкретная причина не подтверждена этим кодом; ответ модели не проверен.",
            EligibilityCategory.ValidationRequired => "Официальный клиент требует проверки аккаунта. Выполните её в штатном интерфейсе Google.",
            EligibilityCategory.AgeVerificationRequired => "Официальный клиент требует возрастную проверку аккаунта.",
            EligibilityCategory.AccountTypeUnsupported => "Официальный сервис не принимает этот тип аккаунта.",
            EligibilityCategory.EligibilityUnknown => "Свежая запись клиента не содержит подтверждённой причины отказа. Не делайте вывод по одному HTTP-коду.",
            EligibilityCategory.AuthenticationFailed => "Официальный клиент сообщает об ошибке аутентификации. Проверьте вход через его штатный интерфейс.",
            EligibilityCategory.QuotaExceeded => "Официальный сервис сообщил об исчерпании квоты.",
            EligibilityCategory.RateLimited => "Официальный сервис временно ограничил частоту запросов.",
            EligibilityCategory.ServiceUnavailable => "Официальный сервис временно недоступен.",
            EligibilityCategory.NetworkError => "В журнале обнаружена сетевая ошибка. Она не подтверждает отказ или допуск аккаунта.",
            _ => "Состояние доступа аккаунта не подтверждено. Ответ модели не проверен."
        };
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
