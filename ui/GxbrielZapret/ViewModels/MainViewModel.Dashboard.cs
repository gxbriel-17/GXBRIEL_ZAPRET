using System.Collections.ObjectModel;
using GxbrielZapret.Localization;
using GxbrielZapret.Models;
using GxbrielZapret.Mvvm;
using GxbrielZapret.Services.Strategies;

namespace GxbrielZapret.ViewModels;

public sealed partial class MainViewModel
{
    public RelayCommand ToggleCustomTargetCommand { get; }
    public RelayCommand EditDashboardTargetCommand { get; }
    public RelayCommand AddDashboardTargetCommand { get; }
    private bool CanEditCustomTargets => !IsRunning && !IsTransitioning && !IsAutoSelecting &&
        !IsDiagnosing && !IsTestingSelectedPreset && !IsProfileVerifying;

    private void ToggleCustomTarget(object? parameter)
    {
        if (parameter is not CustomTarget target || IsRunning || IsTransitioning ||
            IsAutoSelecting || IsDiagnosing || IsTestingSelectedPreset || IsProfileVerifying) return;
        var disabled = new HashSet<string>(Settings.DisabledCustomTargets ?? new(), StringComparer.OrdinalIgnoreCase);
        if (target.IsIncluded) disabled.Add(target.Name);
        else disabled.Remove(target.Name);
        _targets.SetDisabledTargets(disabled, updateAggregate: true);
        Settings.DisabledCustomTargets = disabled.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        _settingsSvc.Save();
        target.IsIncluded = _targets.IsIncluded(target.Name);
        RebuildDiagRows();
        RecordDashboardEvent(Loc.T("Изменён выбор собственных целей"));
    }

    public RelayCommand CycleServicePriorityCommand { get; }

    private int PriorityLevel(SelectedServices service) =>
        Settings.ServicePriorityLevels?.TryGetValue(service.ToString(), out int level) == true
            ? Math.Clamp(level, 0, 2) : 1;

    private double GetServicePriority(SelectedServices service) =>
        SelectedServicePriorities.Get(service) * (PriorityLevel(service) switch { 0 => 0.5, 2 => 2.0, _ => 1.0 });

    private string PriorityText(SelectedServices service) => PriorityLevel(service) switch
    {
        0 => Loc.T("Низкий"),
        2 => Loc.T("Высокий"),
        _ => Loc.T("Обычный")
    };

    public string YouTubePriorityText => PriorityText(SelectedServices.YouTube);
    public string DiscordPriorityText => PriorityText(SelectedServices.Discord);
    public string TelegramPriorityText => PriorityText(SelectedServices.Telegram);
    public string Poe2PriorityText => PriorityText(SelectedServices.PathOfExile2);
    public string LeaguePriorityText => PriorityText(SelectedServices.LeagueOfLegends);
    public string FortnitePriorityText => PriorityText(SelectedServices.Fortnite);

    private void CycleServicePriority(object? parameter)
    {
        if (parameter is not string name || !Enum.TryParse<SelectedServices>(name, out var service) ||
            !Enum.GetValues<SelectedServices>().Contains(service) || service == SelectedServices.None) return;
        Settings.ServicePriorityLevels ??= new();
        Settings.ServicePriorityLevels[service.ToString()] = (PriorityLevel(service) + 1) % 3;
        _settingsSvc.Save();
        if (IsAutoSelecting) _autoCts?.Cancel();
        OnPropertyChanged(nameof(YouTubePriorityText));
        OnPropertyChanged(nameof(DiscordPriorityText));
        OnPropertyChanged(nameof(TelegramPriorityText));
        OnPropertyChanged(nameof(Poe2PriorityText));
        OnPropertyChanged(nameof(LeaguePriorityText));
        OnPropertyChanged(nameof(FortnitePriorityText));
    }
    public string TelegramServiceDashboardText => TelegramChatStatus switch
    {
        DiagStatus.Ok => Loc.T("Чат работает"),
        DiagStatus.Fail => Loc.T("Нет пути"),
        DiagStatus.Running => Loc.T("Недостаточно данных"),
        _ => Loc.T("Не проверено")
    };

    public string TelegramDashboardStatus => Loc.T("Прокси: {0}", TelegramReachabilityText);

    private string _poe2DashboardStatus = Loc.T("Не проверено");
    private DiagStatus _poe2DashboardSeverity = DiagStatus.Pending;
    public string Poe2DashboardStatus
    {
        get => _poe2DashboardStatus;
        private set => SetField(ref _poe2DashboardStatus, value);
    }
    public DiagStatus Poe2DashboardSeverity
    {
        get => _poe2DashboardSeverity;
        private set => SetField(ref _poe2DashboardSeverity, value);
    }

    private void UpdatePoe2Dashboard(int successful, int total, bool isInstance)
    {
        _poeCheckedUtc = DateTime.UtcNow;
        Poe2DashboardSeverity = total == 0 ? DiagStatus.Skip :
            successful == total ? DiagStatus.Ok : successful == 0 ? DiagStatus.Fail : DiagStatus.Skip;
        Poe2DashboardStatus = Loc.T(isInstance ? "TCP инстанса: {0}/{1} · {2}" : "TCP входа: {0}/{1} · {2}", successful, total, DateTime.Now.ToString("HH:mm"));
        OnPropertyChanged(nameof(PoeDashboardResult));
    }

    public ObservableCollection<string> DashboardEvents { get; } = new();
    public bool HasDashboardEvents => DashboardEvents.Count > 0;

    private void ClearDashboardEvents()
    {
        DashboardEvents.Clear();
        OnPropertyChanged(nameof(HasDashboardEvents));
    }

    private string? _lastDashboardMessage;
    private DateTime _lastDashboardTime;
    private int _dashboardRepeatCount;

    private void RecordDashboardEvent(string message)
    {
        var now = DateTime.Now;
        if (_lastDashboardMessage == message && now - _lastDashboardTime < TimeSpan.FromMinutes(1) && DashboardEvents.Count > 0)
        {
            _dashboardRepeatCount++;
            DashboardEvents[0] = $"{now:HH:mm}  {message} ×{_dashboardRepeatCount}";
        }
        else
        {
            _lastDashboardMessage = message;
            _dashboardRepeatCount = 1;
            DashboardEvents.Insert(0, $"{now:HH:mm}  {message}");
        }
        _lastDashboardTime = now;
        while (DashboardEvents.Count > 5) DashboardEvents.RemoveAt(DashboardEvents.Count - 1);
        OnPropertyChanged(nameof(HasDashboardEvents));
    }
}
