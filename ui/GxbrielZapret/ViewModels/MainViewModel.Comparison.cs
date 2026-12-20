using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Collections;
using GxbrielZapret.Mvvm;
using GxbrielZapret.Localization;
using GxbrielZapret.Views;
using System.Windows.Data;
using GxbrielZapret.Models;
using GxbrielZapret.Services.Strategies;

namespace GxbrielZapret.ViewModels;

public sealed record ComparisonRow(string Candidate, string Service, string Stage, string Status,
    long? P95Ms, int? FailedStages, double? DurationMs, string Source)
{
    public string StatusText => Status switch
    {
        "Passed" => Loc.T("Работает"),
        "Failed" => Loc.T("Ошибка"),
        "Inconclusive" => Loc.T("Недостаточно данных"),
        "NotMeasured" => Loc.T("Не проверено"),
        _ => Status
    };
    public string StageText => Stage switch
    {
        "Baseline" => Loc.T("Базовая проверка"),
        "Process" => Loc.T("Процесс"),
        "Application" => Loc.T("Приложение"),
        "Media" => Loc.T("Медиа"),
        "Gateway" => "Gateway",
        "Voice" => Loc.T("Голос"),
        "Chat" => Loc.T("Чат"),
        "GameSession" => Loc.T("Игровая сессия"),
        "Stability" => Loc.T("Стабильность"),
        "PostApply" => Loc.T("После применения"),
        _ => Stage
    };
    public DateTimeOffset? CheckedAt { get; init; }
    public static IEnumerable<ComparisonRow> From(AutoScore score)
    {
        if (score.Assessment is null)
        {
            yield return new(score.Name, "—", "—", score.IsStrictWork ? "WORK" : "—",
                null, null, score.TotalMs, "Общая проверка");
            yield break;
        }
        foreach (var evidence in score.Assessment.AllEvidence)
        {
            bool measured = evidence.Status is ServiceProbeStatus.Passed or ServiceProbeStatus.Failed;
            yield return new(score.Name, evidence.Service.ToString(), evidence.Stage.ToString(),
                evidence.Status.ToString(), evidence.P95Ms,
                measured ? (evidence.Status == ServiceProbeStatus.Failed ? 1 : 0) : null,
                measured ? evidence.Duration.TotalMilliseconds : null, evidence.Detail) { CheckedAt = evidence.StartedAt };
        }
    }
}

public sealed partial class MainViewModel
{
    private readonly ObservableCollection<ComparisonRow> _comparisonRows = new();
    public RelayCommand OpenComparisonCommand => _openComparison ??= new(_ =>
    {
        var window = new StrategyComparisonWindow { DataContext = this };
        if (System.Windows.Application.Current?.MainWindow is { } owner) window.Owner = owner;
        window.ShowDialog();
    });
    private RelayCommand? _openComparison;
    public IReadOnlyList<string> ComparisonSortOptions { get; } = ["Сервис", "p95", "Ошибки", "Время проверки"];
    private string _comparisonSort = "Сервис";
    public string ComparisonSort
    {
        get => _comparisonSort;
        set { if (SetField(ref _comparisonSort, value)) ApplyComparisonSort(); }
    }

    private void ApplyComparisonSort()
    {
        if (ComparisonView is ListCollectionView view) view.CustomSort = new ComparisonComparer(ComparisonSort);
    }

    private sealed class ComparisonComparer(string sort) : IComparer
    {
        public int Compare(object? x, object? y)
        {
            if (x is not ComparisonRow a || y is not ComparisonRow b) return 0;
            int result = sort switch
            {
                "p95" => (a.P95Ms ?? long.MaxValue).CompareTo(b.P95Ms ?? long.MaxValue),
                "Ошибки" => (a.FailedStages ?? int.MaxValue).CompareTo(b.FailedStages ?? int.MaxValue),
                "Время проверки" => Nullable.Compare(b.CheckedAt, a.CheckedAt),
                _ => StringComparer.OrdinalIgnoreCase.Compare(a.Service, b.Service)
            };
            if (result != 0) return result;
            result = StringComparer.OrdinalIgnoreCase.Compare(a.Candidate, b.Candidate);
            return result != 0 ? result : StringComparer.OrdinalIgnoreCase.Compare(a.Stage, b.Stage);
        }
    }
    public ICollectionView? ComparisonView { get; private set; }
    public IReadOnlyList<string> ComparisonServices { get; } =
        new[] { "Все" }.Concat(Enum.GetValues<SelectedServices>().Where(s => s != SelectedServices.None).Select(s => s.ToString())).ToArray();
    private string _comparisonService = "Все";
    public string ComparisonService
    {
        get => _comparisonService;
        set
        {
            if (SetField(ref _comparisonService, value)) ComparisonView?.Refresh();
        }
    }

    private void InitializeComparison()
    {
        ComparisonView = CollectionViewSource.GetDefaultView(_comparisonRows);
        ComparisonView.Filter = item => item is ComparisonRow row && (ComparisonService == "Все" || row.Service == ComparisonService);
        ApplyComparisonSort();
        AutoCandidates.CollectionChanged += (_, _) => RebuildComparisonSubscriptions();
    }

    private readonly HashSet<AutoCandidateRow> _comparisonCandidates = new();
    private void RebuildComparisonSubscriptions()
    {
        foreach (var candidate in _comparisonCandidates)
            candidate.PropertyChanged -= OnComparisonCandidateChanged;
        _comparisonCandidates.Clear();
        foreach (var candidate in AutoCandidates)
        {
            _comparisonCandidates.Add(candidate);
            candidate.PropertyChanged += OnComparisonCandidateChanged;
        }
        RefreshComparisonRows();
    }

    private void OnComparisonCandidateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AutoCandidateRow.Score)) RefreshComparisonRows();
    }

    private void RefreshComparisonRows()
    {
        _comparisonRows.Clear();
        foreach (var candidate in AutoCandidates)
            if (candidate.Score is { } score)
                foreach (var row in ComparisonRow.From(score))
                    _comparisonRows.Add(row);
    }
}
