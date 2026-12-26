using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tally.App.Services;
using Tally.Core.Domain;
using Tally.Core.Services;
using Tally.Core.Stores;

namespace Tally.App.ViewModels;

public sealed class AuditCheckPillViewModel
{
    public AuditCategory Category { get; }
    public string Name { get; }
    public int IssueCount { get; }
    public bool IsSelected { get; }
    public string CountText => IssueCount == 0 ? "OK" : IssueCount.ToString();
    public IBrush DotBrush { get; }

    public AuditCheckPillViewModel(AuditCheckSummary summary, bool isSelected)
    {
        Category = summary.Category;
        Name = summary.Name;
        IssueCount = summary.IssueCount;
        IsSelected = isSelected;
        DotBrush = summary.HighestSeverity switch
        {
            AuditSeverity.Error => new SolidColorBrush(Color.Parse("#E05252")),
            AuditSeverity.Warning => new SolidColorBrush(Color.Parse("#DFA638")),
            AuditSeverity.Info => new SolidColorBrush(Color.Parse("#5CB2F5")),
            _ => new SolidColorBrush(Color.Parse("#2D8E50"))
        };
    }
}

public sealed class AuditIssueRowViewModel
{
    public AuditIssue Issue { get; }
    public int SeverityRank => (int)Issue.Severity;
    public string SeverityLabel => Issue.Severity.ToString();
    public IBrush SeverityBg { get; }
    public IBrush SeverityFg { get; }
    public string CategoryLabel => Issue.CategoryLabel;
    public string DateDisplay => Issue.DateOrKey ?? "—";
    public string Title => Issue.Title;
    public string Detail => Issue.Detail;
    public long AmountSortKey => Issue.AmountCents ?? 0L;
    public string AmountDisplay { get; }
    public IBrush AmountBrush { get; }
    public bool HasAction => Issue.ActionKind != AuditActionKind.None && !string.IsNullOrWhiteSpace(Issue.ActionLabel);
    public string ActionLabel => Issue.ActionLabel ?? string.Empty;
    public bool IsDangerAction => Issue.ActionKind == AuditActionKind.DeleteTransaction;

    public AuditIssueRowViewModel(AuditIssue issue, string currency, bool privacyMode)
    {
        Issue = issue;

        (SeverityBg, SeverityFg) = issue.Severity switch
        {
            AuditSeverity.Error => (new SolidColorBrush(Color.Parse("#331B1B")), new SolidColorBrush(Color.Parse("#E06666"))),
            AuditSeverity.Warning => (new SolidColorBrush(Color.Parse("#382B14")), new SolidColorBrush(Color.Parse("#DFA638"))),
            _ => (new SolidColorBrush(Color.Parse("#1A2C3E")), new SolidColorBrush(Color.Parse("#5CB2F5")))
        };

        if (issue.AmountCents.HasValue)
        {
            AmountDisplay = CurrencyFormatter.FormatCents(issue.AmountCents.Value, currency, false, privacyMode);
            AmountBrush = issue.AmountCents.Value >= 0
                ? new SolidColorBrush(Color.Parse("#2D8E50"))
                : new SolidColorBrush(Color.Parse("#E05252"));
        }
        else
        {
            AmountDisplay = "—";
            AmountBrush = new SolidColorBrush(Color.Parse("#6E7075"));
        }
    }
}

public sealed partial class AuditViewModel : ViewModelBase
{
    private readonly FinanceStore _finance;
    private readonly SecuritiesStore _securities;
    private readonly SettingsStore _settings;
    private readonly PriceRefreshService _priceRefresh;
    private readonly INavigationService _navigation;
    private readonly INotificationService _notifications;
    private readonly IDialogService _dialogs;
    private readonly TransactionsViewModel _transactionsVm;
    private readonly TradesViewModel _tradesVm;

    private DataAuditReport? _lastReport;
    private AuditCategory? _selectedCategory;

    public ObservableCollection<AuditCheckPillViewModel> Checks { get; } = [];
    public ObservableCollection<AuditIssueRowViewModel> Rows { get; } = [];

    [ObservableProperty] private int _errorCount;
    [ObservableProperty] private int _warningCount;
    [ObservableProperty] private int _infoCount;
    [ObservableProperty] private string _passedChecksDisplay = "0 / 7";
    [ObservableProperty] private IBrush _errorCountBrush = new SolidColorBrush(Color.Parse("#909296"));
    [ObservableProperty] private IBrush _warningCountBrush = new SolidColorBrush(Color.Parse("#909296"));
    [ObservableProperty] private IBrush _passedChecksBrush = new SolidColorBrush(Color.Parse("#2D8E50"));

    [ObservableProperty] private string _severityFilter = "All"; // All | Error | Warning | Info
    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private bool _isAllClear;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _resultSummary = string.Empty;

    public bool IsFilterAll => SeverityFilter == "All";
    public bool IsFilterError => SeverityFilter == "Error";
    public bool IsFilterWarning => SeverityFilter == "Warning";
    public bool IsFilterInfo => SeverityFilter == "Info";

    partial void OnSearchTextChanged(string value) => ApplyFilters();

    public AuditViewModel(
        FinanceStore finance,
        SecuritiesStore securities,
        SettingsStore settings,
        PriceRefreshService priceRefresh,
        INavigationService navigation,
        INotificationService notifications,
        IDialogService dialogs,
        TransactionsViewModel transactionsVm,
        TradesViewModel tradesVm)
    {
        _finance = finance;
        _securities = securities;
        _settings = settings;
        _priceRefresh = priceRefresh;
        _navigation = navigation;
        _notifications = notifications;
        _dialogs = dialogs;
        _transactionsVm = transactionsVm;
        _tradesVm = tradesVm;

        _finance.Changed += Refresh;
        _securities.Changed += Refresh;
        _settings.Changed += Refresh;
        Refresh();
    }

    public override void OnNavigatedTo() => Refresh();

    [RelayCommand]
    private void RunAudit() => Refresh();

    [RelayCommand]
    private void SetSeverityFilter(string filter)
    {
        SeverityFilter = filter;
        OnPropertyChanged(nameof(IsFilterAll));
        OnPropertyChanged(nameof(IsFilterError));
        OnPropertyChanged(nameof(IsFilterWarning));
        OnPropertyChanged(nameof(IsFilterInfo));
        ApplyFilters();
    }

    [RelayCommand]
    private void ToggleCategoryFilter(AuditCheckPillViewModel pill)
    {
        _selectedCategory = _selectedCategory == pill.Category ? null : pill.Category;
        RebuildCheckPills();
        ApplyFilters();
    }

    [RelayCommand]
    private void ClearFilters()
    {
        _selectedCategory = null;
        SearchText = string.Empty;
        SetSeverityFilter("All");
        RebuildCheckPills();
    }

    private void Refresh()
    {
        Dispatcher.UIThread.Post(BuildReport);
    }

    private void BuildReport()
    {
        _lastReport = DataAuditEngine.Run(
            _finance.Transactions,
            _finance.TriageTransactions,
            _finance.Categories,
            _finance.Accounts,
            _finance.Rules,
            _securities.Securities,
            _securities.SecurityTransactions,
            _securities.SecurityPriceCache,
            _securities.SecurityPerformancePrices);

        ErrorCount = _lastReport.ErrorCount;
        WarningCount = _lastReport.WarningCount;
        InfoCount = _lastReport.InfoCount;
        PassedChecksDisplay = $"{_lastReport.PassedCheckCount} / {_lastReport.Checks.Count}";

        ErrorCountBrush = ErrorCount > 0
            ? new SolidColorBrush(Color.Parse("#E05252"))
            : new SolidColorBrush(Color.Parse("#2D8E50"));
        WarningCountBrush = WarningCount > 0
            ? new SolidColorBrush(Color.Parse("#DFA638"))
            : new SolidColorBrush(Color.Parse("#2D8E50"));
        PassedChecksBrush = _lastReport.PassedCheckCount == _lastReport.Checks.Count
            ? new SolidColorBrush(Color.Parse("#2D8E50"))
            : new SolidColorBrush(Color.Parse("#C1C2C5"));

        IsAllClear = _lastReport.Issues.Count == 0;
        RebuildCheckPills();
        ApplyFilters();
    }

    private void RebuildCheckPills()
    {
        Checks.Clear();
        if (_lastReport is null) return;
        foreach (var c in _lastReport.Checks)
        {
            Checks.Add(new AuditCheckPillViewModel(c, _selectedCategory == c.Category));
        }
    }

    private void ApplyFilters()
    {
        Rows.Clear();
        if (_lastReport is null) return;

        var currency = _settings.Currency;
        var privacy = _settings.PrivacyMode;
        var query = SearchText.Trim();

        foreach (var issue in _lastReport.Issues)
        {
            if (_selectedCategory.HasValue && issue.Category != _selectedCategory.Value)
                continue;

            if (SeverityFilter == "Error" && issue.Severity != AuditSeverity.Error) continue;
            if (SeverityFilter == "Warning" && issue.Severity != AuditSeverity.Warning) continue;
            if (SeverityFilter == "Info" && issue.Severity != AuditSeverity.Info) continue;

            if (!string.IsNullOrEmpty(query))
            {
                bool hit =
                    issue.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    issue.Detail.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    issue.CategoryLabel.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    (issue.DateOrKey?.Contains(query, StringComparison.OrdinalIgnoreCase) == true);
                if (!hit) continue;
            }

            Rows.Add(new AuditIssueRowViewModel(issue, currency, privacy));
        }

        ResultSummary = _lastReport.Issues.Count == 0
            ? "No issues found"
            : $"Showing {Rows.Count} of {_lastReport.Issues.Count} issue{(_lastReport.Issues.Count == 1 ? "" : "s")}";
    }

    [RelayCommand]
    private async Task ExecuteIssueActionAsync(AuditIssueRowViewModel row)
    {
        var issue = row.Issue;
        switch (issue.ActionKind)
        {
            case AuditActionKind.InspectTransaction:
                if (!string.IsNullOrWhiteSpace(issue.EntityId))
                {
                    _transactionsVm.InspectTransactionById(issue.EntityId);
                    _navigation.NavigateTo(NavRoute.Transactions);
                }
                break;

            case AuditActionKind.DeleteTransaction:
                if (!string.IsNullOrWhiteSpace(issue.EntityId))
                {
                    var txn = _finance.Transactions.FirstOrDefault(t => t.Id == issue.EntityId);
                    if (txn is null) return;
                    if (!await _dialogs.ConfirmAsync("Delete Duplicate Transaction", $"Delete '{txn.Description}' on {txn.Date}?", "Delete", isDanger: true))
                        return;
                    _finance.DeleteTransaction(txn.Id);
                    _notifications.ShowUndo("Transaction Deleted", txn.Description, () => _finance.AddTransaction(txn));
                }
                break;

            case AuditActionKind.ClearOrphanedCategory:
                if (!string.IsNullOrWhiteSpace(issue.EntityId))
                {
                    var txn = _finance.Transactions.FirstOrDefault(t => t.Id == issue.EntityId);
                    if (txn is null) return;
                    _finance.UpdateTransaction(txn with { CategoryId = null });
                    _notifications.ShowSuccess("Cleared Orphaned Category", txn.Description);
                }
                break;

            case AuditActionKind.ClearOrphanedTransfer:
                if (!string.IsNullOrWhiteSpace(issue.EntityId))
                {
                    var txn = _finance.Transactions.FirstOrDefault(t => t.Id == issue.EntityId);
                    if (txn is null) return;
                    _finance.UpdateTransaction(txn with { TransferAccountId = null });
                    _notifications.ShowSuccess("Cleared Orphaned Transfer", txn.Description);
                }
                break;

            case AuditActionKind.ClearOrphanedGroupId:
                if (!string.IsNullOrWhiteSpace(issue.EntityId))
                {
                    var txn = _finance.Transactions.FirstOrDefault(t => t.Id == issue.EntityId);
                    if (txn is null) return;
                    _finance.UpdateTransaction(txn with { GroupId = null });
                    _notifications.ShowSuccess("Split Ungrouped", txn.Description);
                }
                break;

            case AuditActionKind.OpenRules:
                _navigation.NavigateTo(NavRoute.Rules);
                break;

            case AuditActionKind.OpenSecurities:
                _navigation.NavigateTo(NavRoute.Securities);
                break;

            case AuditActionKind.OpenTrades:
                if (!string.IsNullOrWhiteSpace(issue.EntityId))
                {
                    _tradesVm.FilterBySecurityId(issue.EntityId);
                }
                _navigation.NavigateTo(NavRoute.Trades);
                break;

            case AuditActionKind.FetchMissingPrices:
                if (IsBusy) return;
                IsBusy = true;
                try
                {
                    var (count, errors) = await _priceRefresh.RefreshPerformancePricesAsync();
                    if (errors.Count > 0)
                        _notifications.ShowWarning("Price Sync Completed with Warnings", $"Updated {count} security(s). Errors: {string.Join("; ", errors)}");
                    else
                        _notifications.ShowSuccess("Prices Updated", $"Synced daily & monthly prices for {count} security(s).");
                }
                finally
                {
                    IsBusy = false;
                }
                break;
        }
    }
}
