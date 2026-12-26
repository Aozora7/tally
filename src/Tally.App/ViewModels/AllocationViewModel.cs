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
    public long TradeCents { get; }
    public double AfterDevPct { get; }

    public string CurrentValueDisplay { get; }
    public string CurrentPctDisplay { get; }
    public string TargetPctDisplay { get; }
    public string DeviationPctDisplay { get; }
    public IBrush DeviationPctBrush { get; }
    public string TargetValueDisplay { get; }
    public string DeviationValueDisplay { get; }
    public IBrush DeviationValueBrush { get; }

    public bool HasTrade { get; }
    public string TradeDisplay { get; }
    public IBrush TradeBadgeBg { get; }
    public IBrush TradeBadgeFg { get; }
    public string AfterDevDisplay { get; }
    public IBrush AfterDevBrush { get; }

    public AllocationRowViewModel(
        string ticker,
        long currentValueCents,
        double currentPct,
        double targetPct,
        double deviationPct,
        long targetValueCents,
        long deviationValueCents,
        long tradeCents,
        double afterDevPct,
        string currentValueDisplay,
        string currentPctDisplay,
        string targetPctDisplay,
        string deviationPctDisplay,
        IBrush deviationPctBrush,
        string targetValueDisplay,
        string deviationValueDisplay,
        IBrush deviationValueBrush,
        bool hasTrade,
        string tradeDisplay,
        IBrush tradeBadgeBg,
        IBrush tradeBadgeFg,
        string afterDevDisplay,
        IBrush afterDevBrush)
    {
        Ticker = ticker;
        CurrentValueCents = currentValueCents;
        CurrentPct = currentPct;
        TargetPct = targetPct;
        DeviationPct = deviationPct;
        TargetValueCents = targetValueCents;
        DeviationValueCents = deviationValueCents;
        TradeCents = tradeCents;
        AfterDevPct = afterDevPct;
        CurrentValueDisplay = currentValueDisplay;
        CurrentPctDisplay = currentPctDisplay;
        TargetPctDisplay = targetPctDisplay;
        DeviationPctDisplay = deviationPctDisplay;
        DeviationPctBrush = deviationPctBrush;
        TargetValueDisplay = targetValueDisplay;
        DeviationValueDisplay = deviationValueDisplay;
        DeviationValueBrush = deviationValueBrush;
        HasTrade = hasTrade;
        TradeDisplay = tradeDisplay;
        TradeBadgeBg = tradeBadgeBg;
        TradeBadgeFg = tradeBadgeFg;
        AfterDevDisplay = afterDevDisplay;
        AfterDevBrush = afterDevBrush;
    }
}

public sealed partial class AllocationViewModel : ViewModelBase
{
    private readonly SecuritiesStore _store;
    private readonly SettingsStore _settings;
    private CancellationTokenSource? _saveDebounceCts;
    private bool _isLoadingRules;
    private bool _syncingAmount;

    private List<HoldingSnapshot> _currentHoldings = [];
    private Dictionary<string, long> _latestPriceByTicker = new(StringComparer.Ordinal);
    private IReadOnlyDictionary<string, double> _solvedTargets = new Dictionary<string, double>();

    public ObservableCollection<AllocationRuleLineViewModel> RuleLines { get; } = [];
    public ObservableCollection<AllocationRowViewModel> AllocationRows { get; } = [];

    [ObservableProperty] private string? _solverError;
    [ObservableProperty] private double _rebalanceSliderValue;
    [ObservableProperty] private string _rebalanceAmountText = "0";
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

    [RelayCommand]
    private void SetPresetAmount(string amountStr)
    {
        if (!double.TryParse(amountStr, NumberStyles.Number, CultureInfo.InvariantCulture, out var val))
            return;

        _syncingAmount = true;
        RebalanceSliderValue = Math.Clamp(val, -10_000, 10_000);
        RebalanceAmountText = val.ToString("0", CultureInfo.InvariantCulture);
        _syncingAmount = false;
        RebuildAllocationTable();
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

    partial void OnRebalanceSliderValueChanged(double value)
    {
        if (_syncingAmount) return;
        _syncingAmount = true;
        double rounded = Math.Round(value, MidpointRounding.AwayFromZero);
        RebalanceAmountText = rounded.ToString("0", CultureInfo.InvariantCulture);
        _syncingAmount = false;
        RebuildAllocationTable();
    }

    partial void OnRebalanceAmountTextChanged(string value)
    {
        if (_syncingAmount) return;
        _syncingAmount = true;
        if (double.TryParse(value.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed))
        {
            RebalanceSliderValue = Math.Clamp(parsed, -10_000, 10_000);
        }
        else if (string.IsNullOrWhiteSpace(value))
        {
            RebalanceSliderValue = 0;
        }
        _syncingAmount = false;
        RebuildAllocationTable();
    }

    private void Recompute()
    {
        // Use PositionAnalytics so holdings & unit prices reflect freshest daily/intraday/monthly cache
        var pos = PositionAnalytics.Compute(
            _store.Securities,
            _store.SecurityTransactions,
            _store.SecurityPriceCache,
            _store.SecurityPerformancePrices,
            _store.SecurityPerformanceIntradayPrices);

        _currentHoldings = pos.ActivePositions
            .Select(p => new HoldingSnapshot(p.Ticker, p.CurrentValueCents))
            .ToList();

        _latestPriceByTicker = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var p in pos.ActivePositions)
        {
            if (p.CurrentPrice > 0) _latestPriceByTicker[p.Ticker] = p.CurrentPrice;
        }

        // Also include latest known price for any 0-unit target security (e.g. from daily/monthly cache)
        var secById = _store.Securities.ToDictionary(s => s.Id, StringComparer.Ordinal);
        foreach (var g in _store.SecurityPerformancePrices.Where(p => p.Price > 0).GroupBy(p => p.SecurityId))
        {
            if (secById.TryGetValue(g.Key, out var sec) && !_latestPriceByTicker.ContainsKey(sec.Ticker))
            {
                _latestPriceByTicker[sec.Ticker] = g.OrderBy(x => x.Date, StringComparer.Ordinal).Last().Price;
            }
        }
        foreach (var g in _store.SecurityPriceCache.Where(p => p.Price > 0).GroupBy(p => p.SecurityId))
        {
            if (secById.TryGetValue(g.Key, out var sec) && !_latestPriceByTicker.ContainsKey(sec.Ticker))
            {
                _latestPriceByTicker[sec.Ticker] = g.OrderBy(x => x.YearMonth, StringComparer.Ordinal).Last().Price;
            }
        }

        var knownTickers = _store.Securities.Select(s => s.Ticker).Distinct(StringComparer.Ordinal).ToList();
        var solve = AllocationSolver.Solve(RuleLines.Select(r => r.Equation), knownTickers);

        if (!solve.Success)
        {
            SolverError = RuleLines.Count > 0 ? solve.Error : null;
            _solvedTargets = new Dictionary<string, double>();
            AllocationRows.Clear();
            AllocationTotal = null;
            HasRecommendation = false;
            RecommendationTitle = string.Empty;
            return;
        }

        SolverError = null;
        _solvedTargets = solve.Targets;
        RebuildAllocationTable();
    }

    private void RebuildAllocationTable()
    {
        var currency = _settings.Currency;
        var privacy = _settings.PrivacyMode;

        if (_solvedTargets.Count == 0)
        {
            AllocationRows.Clear();
            AllocationTotal = null;
            HasRecommendation = false;
            return;
        }

        long depositCents = 0;
        if (!string.IsNullOrWhiteSpace(RebalanceAmountText) &&
            decimal.TryParse(RebalanceAmountText.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var amtDec))
        {
            depositCents = (long)Math.Round(amtDec * 100m, MidpointRounding.AwayFromZero);
        }

        var rec = depositCents != 0
            ? AllocationSolver.ComputeRebalanceRecommendation(_currentHoldings, _solvedTargets, depositCents)
            : null;

        var warnBrush = new SolidColorBrush(Color.Parse("#DFA638"));
        var normalBrush = new SolidColorBrush(Color.Parse("#C1C2C5"));
        var mutedBrush = new SolidColorBrush(Color.Parse("#6E7075"));
        var incomeBrush = new SolidColorBrush(Color.Parse("#2D8E50"));
        var expenseBrush = new SolidColorBrush(Color.Parse("#E05252"));
        var buyBg = new SolidColorBrush(Color.Parse("#192E22"));
        var buyFg = new SolidColorBrush(Color.Parse("#52C478"));
        var sellBg = new SolidColorBrush(Color.Parse("#331B1B"));
        var sellFg = new SolidColorBrush(Color.Parse("#E06666"));

        Dictionary<string, RebalanceDeviationRow>? afterByTicker = null;
        if (rec is not null)
        {
            HasRecommendation = true;
            afterByTicker = rec.ResultingAllocations.ToDictionary(r => r.Ticker, StringComparer.Ordinal);
            var action = rec.IsBuy ? "Buy" : "Sell";
            var unitsNote = FormatEstimatedUnits(rec.Ticker, rec.AmountCents, privacy);
            RecommendationTitle = $"{action} {CurrencyFormatter.FormatCents(rec.AmountCents, currency, false, privacy)}{unitsNote} of {rec.Ticker}";
            RecommendationBrush = rec.IsBuy ? incomeBrush : expenseBrush;
        }
        else
        {
            HasRecommendation = false;
            RecommendationTitle = string.Empty;
        }

        var holdingMap = _currentHoldings.ToDictionary(h => h.Ticker, h => h.ValueCents, StringComparer.Ordinal);
        long totalCurrent = _currentHoldings.Sum(h => h.ValueCents);

        var allTickers = _solvedTargets.Keys
            .Union(holdingMap.Keys, StringComparer.Ordinal)
            .OrderBy(t => t, StringComparer.Ordinal)
            .ToList();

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

            bool isRecommendedRow = rec is not null && string.Equals(rec.Ticker, ticker, StringComparison.Ordinal);
            long tradeCents = isRecommendedRow ? (rec!.IsBuy ? rec.AmountCents : -rec.AmountCents) : 0L;
            string tradeDisp = "—";
            IBrush tBg = Brushes.Transparent;
            IBrush tFg = mutedBrush;

            if (isRecommendedRow && rec is not null)
            {
                var sign = rec.IsBuy ? "+" : "-";
                var unitsSuffix = FormatEstimatedUnitsCompact(ticker, rec.AmountCents, privacy);
                tradeDisp = $"{sign}{CurrencyFormatter.FormatCents(rec.AmountCents, currency, true, privacy)}{unitsSuffix}";
                tBg = rec.IsBuy ? buyBg : sellBg;
                tFg = rec.IsBuy ? buyFg : sellFg;
            }

            double afterDev = 0.0;
            string afterDevDisp = "—";
            IBrush afterDevBrush = mutedBrush;
            if (afterByTicker is not null && afterByTicker.TryGetValue(ticker, out var afterRow))
            {
                afterDev = afterRow.Deviation;
                afterDevDisp = CurrencyFormatter.FormatPercent(afterRow.Deviation, signed: true, decimals: 2);
                afterDevBrush = Math.Abs(afterRow.Deviation) >= 0.005 ? warnBrush : buyFg;
            }

            AllocationRows.Add(new AllocationRowViewModel(
                ticker,
                curVal,
                curPct,
                targetPct,
                devPct,
                targetVal,
                devVal,
                tradeCents,
                afterDev,
                CurrencyFormatter.FormatCents(curVal, currency, false, privacy),
                CurrencyFormatter.FormatPercent(curPct, signed: false, decimals: 2),
                CurrencyFormatter.FormatPercent(targetPct, signed: false, decimals: 2),
                CurrencyFormatter.FormatPercent(devPct, signed: true, decimals: 2),
                devPctBrush,
                CurrencyFormatter.FormatCents(targetVal, currency, false, privacy),
                CurrencyFormatter.FormatCents(devVal, currency, false, privacy),
                devValBrush,
                isRecommendedRow,
                tradeDisp,
                tBg,
                tFg,
                afterDevDisp,
                afterDevBrush));
        }

        if (allTickers.Count > 0)
        {
            string totalTradeText = rec is not null
                ? $"New: {CurrencyFormatter.FormatCents(totalCurrent + depositCents, currency, true, privacy)}"
                : "";
            AllocationTotal = new AllocationRowViewModel(
                "Total",
                totalCurrent,
                1.0,
                1.0,
                0.0,
                totalCurrent,
                0L,
                depositCents,
                0.0,
                CurrencyFormatter.FormatCents(totalCurrent, currency, false, privacy),
                "100.00%",
                "100.00%",
                "",
                normalBrush,
                CurrencyFormatter.FormatCents(totalCurrent, currency, false, privacy),
                "",
                normalBrush,
                false,
                totalTradeText,
                Brushes.Transparent,
                normalBrush,
                "",
                normalBrush);
        }
    }

    private string FormatEstimatedUnits(string ticker, long amountCents, bool privacy)
    {
        if (privacy) return string.Empty;
        if (!_latestPriceByTicker.TryGetValue(ticker, out var priceScaled) || priceScaled <= 0)
            return string.Empty;

        decimal priceDollars = SecuritiesMath.FromScaledPrice(priceScaled);
        decimal units = (amountCents / 100m) / priceDollars;
        return $" (~{units.ToString("0.##", CultureInfo.InvariantCulture)} units)";
    }

    private string FormatEstimatedUnitsCompact(string ticker, long amountCents, bool privacy)
    {
        if (privacy) return string.Empty;
        if (!_latestPriceByTicker.TryGetValue(ticker, out var priceScaled) || priceScaled <= 0)
            return string.Empty;

        decimal priceDollars = SecuritiesMath.FromScaledPrice(priceScaled);
        decimal units = (amountCents / 100m) / priceDollars;
        return $" (~{units.ToString("0.#", CultureInfo.InvariantCulture)} u)";
    }
}
