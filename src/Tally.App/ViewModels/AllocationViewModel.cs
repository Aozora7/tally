using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tally.Core.Domain;
using Tally.Core.Stores;

namespace Tally.App.ViewModels;

public sealed partial class AllocationRuleLineViewModel : ObservableObject
{
    private readonly Action _onChanged;
    [ObservableProperty] private string _equation;

    public AllocationRuleLineViewModel(string equation, Action onChanged)
    {
        _equation = equation;
        _onChanged = onChanged;
    }

    partial void OnEquationChanged(string value) => _onChanged();
}

public sealed class AllocationRowViewModel
{
    public string Ticker { get; }
    public long CurrentValueCents { get; }
    public double CurrentPct { get; }
    public double TargetPct { get; }
    public double DeviationPct { get; }
    public long TargetValueCents { get; }
    public long DeviationValueCents { get; }
    public string CurrentValueDisplay { get; }
    public string CurrentPctDisplay { get; }
    public string TargetPctDisplay { get; }
    public string DeviationPctDisplay { get; }
    public IBrush DeviationPctBrush { get; }
    public string TargetValueDisplay { get; }
    public string DeviationValueDisplay { get; }
    public IBrush DeviationValueBrush { get; }

    public AllocationRowViewModel(
        string ticker,
        long currentValueCents,
        double currentPct,
        double targetPct,
        double deviationPct,
        long targetValueCents,
        long deviationValueCents,
        string currentValueDisplay,
        string currentPctDisplay,
        string targetPctDisplay,
        string deviationPctDisplay,
        IBrush deviationPctBrush,
        string targetValueDisplay,
        string deviationValueDisplay,
        IBrush deviationValueBrush)
    {
        Ticker = ticker;
        CurrentValueCents = currentValueCents;
        CurrentPct = currentPct;
        TargetPct = targetPct;
        DeviationPct = deviationPct;
        TargetValueCents = targetValueCents;
        DeviationValueCents = deviationValueCents;
        CurrentValueDisplay = currentValueDisplay;
        CurrentPctDisplay = currentPctDisplay;
        TargetPctDisplay = targetPctDisplay;
        DeviationPctDisplay = deviationPctDisplay;
        DeviationPctBrush = deviationPctBrush;
        TargetValueDisplay = targetValueDisplay;
        DeviationValueDisplay = deviationValueDisplay;
        DeviationValueBrush = deviationValueBrush;
    }
}

public sealed class RebalancePreviewRowViewModel
{
    public string Ticker { get; }
    public long NewValueCents { get; }
    public double NewPct { get; }
    public double TargetPct { get; }
    public double Deviation { get; }
    public string NewValueDisplay { get; }
    public string NewPctDisplay { get; }
    public string TargetPctDisplay { get; }
    public string DeviationDisplay { get; }
    public IBrush DeviationBrush { get; }

    public RebalancePreviewRowViewModel(RebalanceDeviationRow row, string currency, bool privacyMode)
    {
        Ticker = row.Ticker;
        NewValueCents = row.NewValueCents;
        NewPct = row.NewPercent;
        TargetPct = row.TargetPercent;
        Deviation = row.Deviation;
        NewValueDisplay = CurrencyFormatter.FormatCents(row.NewValueCents, currency, false, privacyMode);
        NewPctDisplay = CurrencyFormatter.FormatPercent(row.NewPercent, signed: false, decimals: 2);
        TargetPctDisplay = CurrencyFormatter.FormatPercent(row.TargetPercent, signed: false, decimals: 2);
        DeviationDisplay = CurrencyFormatter.FormatPercent(row.Deviation, signed: true, decimals: 2);
        DeviationBrush = Math.Abs(row.Deviation) >= 0.005
            ? new SolidColorBrush(Color.Parse("#DFA638"))
            : new SolidColorBrush(Color.Parse("#A6A7AB"));
    }
}

public sealed partial class AllocationViewModel : ViewModelBase
{
    private readonly SecuritiesStore _store;
    private readonly SettingsStore _settings;
    private CancellationTokenSource? _saveDebounceCts;
    private bool _isLoadingRules;

    private List<HoldingSnapshot> _currentHoldings = [];
    private IReadOnlyDictionary<string, double> _solvedTargets = new Dictionary<string, double>();

    public ObservableCollection<AllocationRuleLineViewModel> RuleLines { get; } = [];
    public ObservableCollection<AllocationRowViewModel> AllocationRows { get; } = [];
    public ObservableCollection<RebalancePreviewRowViewModel> RebalancePreviewRows { get; } = [];

    [ObservableProperty] private string? _solverError;
    [ObservableProperty] private string _rebalanceAmountText = string.Empty;
    [ObservableProperty] private bool _hasRecommendation;
    [ObservableProperty] private string _recommendationTitle = string.Empty;
    [ObservableProperty] private IBrush _recommendationBrush = new SolidColorBrush(Color.Parse("#2D8E50"));
    [ObservableProperty] private AllocationRowViewModel? _allocationTotal;

    public bool HasAllocationTotal => AllocationTotal is not null;

    partial void OnAllocationTotalChanged(AllocationRowViewModel? value) => OnPropertyChanged(nameof(HasAllocationTotal));

    public AllocationViewModel(SecuritiesStore store, SettingsStore settings)
    {
        _store = store;
        _settings = settings;

        _store.Changed += RefreshAll;
        _settings.Changed += OnSettingsChanged;
        LoadRulesFromSettings();
        Recompute();
    }

    public override void OnNavigatedTo()
    {
        LoadRulesFromSettings();
        Recompute();
    }

    private void OnSettingsChanged()
    {
        Dispatcher.UIThread.Post(() =>
        {
            var stored = _settings.AllocationRules;
            var current = RuleLines.Select(r => r.Equation).ToList();
            if (!stored.SequenceEqual(current))
            {
                LoadRulesFromSettings();
            }
            Recompute();
        });
    }

    private void RefreshAll() => Dispatcher.UIThread.Post(Recompute);

    private void LoadRulesFromSettings()
    {
        _isLoadingRules = true;
        RuleLines.Clear();
        foreach (var line in _settings.AllocationRules)
        {
            RuleLines.Add(new AllocationRuleLineViewModel(line, OnRuleTextChanged));
        }
        _isLoadingRules = false;
    }

    [RelayCommand]
    private void AddRule()
    {
        RuleLines.Add(new AllocationRuleLineViewModel(string.Empty, OnRuleTextChanged));
        SaveRulesDebounced();
    }

    [RelayCommand]
    private void DeleteRule(AllocationRuleLineViewModel line)
    {
        RuleLines.Remove(line);
        SaveRulesDebounced();
        Recompute();
    }

    private void OnRuleTextChanged()
    {
        if (_isLoadingRules) return;
        SaveRulesDebounced();
        Recompute();
    }

    private void SaveRulesDebounced()
    {
        _saveDebounceCts?.Cancel();
        var cts = new CancellationTokenSource();
        _saveDebounceCts = cts;
        var snapshot = RuleLines.Select(r => r.Equation).ToList();

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(500, cts.Token);
                Dispatcher.UIThread.Post(() => _settings.SetAllocationRules(snapshot));
            }
            catch (TaskCanceledException) { }
        });
    }

    partial void OnRebalanceAmountTextChanged(string value) => RecomputeRebalance();

    private void Recompute()
    {
        var currency = _settings.Currency;
        var privacy = _settings.PrivacyMode;

        var perf = PortfolioPerformance.Compute(
            _store.Securities,
            _store.SecurityTransactions,
            _store.SecurityPriceCache);

        var latest = perf.LatestCheckpoint;
        _currentHoldings = latest is not null
            ? latest.Holdings.Select(h => new HoldingSnapshot(h.Ticker, h.ValueCents)).ToList()
            : [];

        var knownTickers = _store.Securities.Select(s => s.Ticker).Distinct(StringComparer.Ordinal).ToList();
        var solve = AllocationSolver.Solve(RuleLines.Select(r => r.Equation), knownTickers);

        if (!solve.Success)
        {
            SolverError = RuleLines.Count > 0 ? solve.Error : null;
            _solvedTargets = new Dictionary<string, double>();
            AllocationRows.Clear();
            AllocationTotal = null;
            RecomputeRebalance();
            return;
        }

        SolverError = null;
        _solvedTargets = solve.Targets;

        var holdingMap = _currentHoldings.ToDictionary(h => h.Ticker, h => h.ValueCents, StringComparer.Ordinal);
        long totalCurrent = _currentHoldings.Sum(h => h.ValueCents);

        var allTickers = _solvedTargets.Keys
            .Union(holdingMap.Keys, StringComparer.Ordinal)
            .OrderBy(t => t, StringComparer.Ordinal)
            .ToList();

        var warnBrush = new SolidColorBrush(Color.Parse("#DFA638"));
        var normalBrush = new SolidColorBrush(Color.Parse("#C1C2C5"));
        var incomeBrush = new SolidColorBrush(Color.Parse("#2D8E50"));
        var expenseBrush = new SolidColorBrush(Color.Parse("#E05252"));

        AllocationRows.Clear();
        AllocationTotal = null;
        foreach (var ticker in allTickers)
        {
            long curVal = holdingMap.TryGetValue(ticker, out var v) ? v : 0L;
            double curPct = totalCurrent > 0 ? (double)curVal / totalCurrent : 0.0;
            double targetPct = _solvedTargets.TryGetValue(ticker, out var tp) ? tp : 0.0;
            double devPct = curPct - targetPct;

            long targetVal = (long)Math.Round(totalCurrent * targetPct, MidpointRounding.AwayFromZero);
            long devVal = curVal - targetVal;

            var devPctBrush = Math.Abs(devPct) >= 0.005 ? warnBrush : normalBrush;
            var devValBrush = Math.Abs(devVal) >= 100
                ? (devVal > 0 ? incomeBrush : expenseBrush)
                : normalBrush;

            AllocationRows.Add(new AllocationRowViewModel(
                ticker,
                curVal,
                curPct,
                targetPct,
                devPct,
                targetVal,
                devVal,
                CurrencyFormatter.FormatCents(curVal, currency, false, privacy),
                CurrencyFormatter.FormatPercent(curPct, signed: false, decimals: 2),
                CurrencyFormatter.FormatPercent(targetPct, signed: false, decimals: 2),
                CurrencyFormatter.FormatPercent(devPct, signed: true, decimals: 2),
                devPctBrush,
                CurrencyFormatter.FormatCents(targetVal, currency, false, privacy),
                CurrencyFormatter.FormatCents(devVal, currency, false, privacy),
                devValBrush));
        }

        if (allTickers.Count > 0)
        {
            AllocationTotal = new AllocationRowViewModel(
                "Total",
                totalCurrent,
                1.0,
                1.0,
                0.0,
                totalCurrent,
                0L,
                CurrencyFormatter.FormatCents(totalCurrent, currency, false, privacy),
                "100.00%",
                "100.00%",
                "",
                normalBrush,
                CurrencyFormatter.FormatCents(totalCurrent, currency, false, privacy),
                "",
                normalBrush);
        }

        RecomputeRebalance();
    }

    private void RecomputeRebalance()
    {
        RebalancePreviewRows.Clear();
        HasRecommendation = false;

        if (_solvedTargets.Count == 0 || string.IsNullOrWhiteSpace(RebalanceAmountText))
            return;

        if (!decimal.TryParse(RebalanceAmountText.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var amtDec) || amtDec == 0)
            return;

        long depositCents = (long)Math.Round(amtDec * 100m, MidpointRounding.AwayFromZero);
        var rec = AllocationSolver.ComputeRebalanceRecommendation(_currentHoldings, _solvedTargets, depositCents);
        if (rec is null) return;

        var currency = _settings.Currency;
        var privacy = _settings.PrivacyMode;
        var action = rec.IsBuy ? "Buy" : "Sell";

        HasRecommendation = true;
        RecommendationTitle = $"{action} {CurrencyFormatter.FormatCents(rec.AmountCents, currency, false, privacy)} of {rec.Ticker}";
        RecommendationBrush = rec.IsBuy
            ? new SolidColorBrush(Color.Parse("#2D8E50"))
            : new SolidColorBrush(Color.Parse("#E05252"));

        foreach (var row in rec.ResultingAllocations)
        {
            RebalancePreviewRows.Add(new RebalancePreviewRowViewModel(row, currency, privacy));
        }
    }
}
