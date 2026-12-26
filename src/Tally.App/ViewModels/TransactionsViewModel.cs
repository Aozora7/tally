using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tally.App.Services;
using Tally.App.ViewModels.Modals;
using Tally.App.Views.Modals;
using Tally.Core.Domain;
using Tally.Core.Models;
using Tally.Core.Stores;

namespace Tally.App.ViewModels;

public sealed partial class TransactionRowViewModel : ObservableObject
{
    public Transaction Transaction { get; }
    public string Date => Transaction.Date;
    public long AmountCents => Transaction.Amount;
    public string AmountDisplay { get; }
    public IBrush AmountBrush { get; }
    public string Description => Transaction.Description;
    public string AccountName { get; }
    public string CategoryName { get; }
    public string TransferAccountName { get; }
    public bool IsSplit => !string.IsNullOrWhiteSpace(Transaction.GroupId);

    [ObservableProperty] private bool _isChecked;

    public TransactionRowViewModel(
        Transaction txn,
        IReadOnlyDictionary<string, Account> accMap,
        IReadOnlyDictionary<string, Category> catMap,
        string currency,
        bool privacyMode)
    {
        Transaction = txn;
        AmountDisplay = CurrencyFormatter.FormatCents(txn.Amount, currency, false, privacyMode);
        AmountBrush = txn.Amount >= 0
            ? new SolidColorBrush(Color.Parse("#2D8E50"))
            : new SolidColorBrush(Color.Parse("#E05252"));
        AccountName = accMap.TryGetValue(txn.AccountId, out var a) ? a.Name : "";
        CategoryName = txn.CategoryId is not null && catMap.TryGetValue(txn.CategoryId, out var c) ? c.Name : "";
        TransferAccountName = txn.TransferAccountId is not null && accMap.TryGetValue(txn.TransferAccountId, out var ta) ? ta.Name : "";
    }
}

public sealed partial class TransactionsViewModel : ViewModelBase
{
    private readonly FinanceStore _finance;
    private readonly SettingsStore _settings;
    private readonly IDialogService _dialogs;
    private readonly INotificationService _notifications;
    private readonly INavigationService _navigation;
    private readonly RulesViewModel _rulesVm;

    public ObservableCollection<TransactionRowViewModel> Rows { get; } = [];
    public ObservableCollection<Category> Categories { get; } = [];
    public ObservableCollection<Account> Accounts { get; } = [];
    public ObservableCollection<FilterOption> FilterCategoryOptions { get; } = [];
    public ObservableCollection<FilterOption> FilterAccountOptions { get; } = [];

    private static readonly FilterOption AllCategoriesOption = new(null, "All Categories");
    private static readonly FilterOption AllAccountsOption = new(null, "All Accounts");
    private bool _suppressFilterRefresh;

    // Filters
    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private string _dateFrom = string.Empty;
    [ObservableProperty] private string _dateTo = string.Empty;
    [ObservableProperty] private bool _filterIncome;
    [ObservableProperty] private bool _filterFixed;
    [ObservableProperty] private bool _filterCyclical;
    [ObservableProperty] private bool _filterIrregular;
    [ObservableProperty] private bool _filterTransfersOnly;
    [ObservableProperty] private FilterOption? _filterCategory = AllCategoriesOption;
    [ObservableProperty] private FilterOption? _filterAccount = AllAccountsOption;
    [ObservableProperty] private string _resultSummary = string.Empty;

    // Bulk actions
    [ObservableProperty] private int _checkedCount;
    [ObservableProperty] private Category? _bulkCategory;
    public bool HasBulkSelection => CheckedCount >= 2;

    // Add/Edit Transaction Editor
    [ObservableProperty] private bool _isEditorOpen;
    [ObservableProperty] private string _editorTitle = "Add Transaction";
    [ObservableProperty] private string? _editingTransactionId;
    [ObservableProperty] private string? _editingGroupId;
    [ObservableProperty] private string _editorDate = DateTime.Now.ToString("yyyy-MM-dd");
    [ObservableProperty] private string _editorAmount = string.Empty;
    [ObservableProperty] private string _editorDescription = string.Empty;
    [ObservableProperty] private Account? _editorAccount;
    [ObservableProperty] private Category? _editorCategory;
    [ObservableProperty] private Account? _editorTransferAccount;
    [ObservableProperty] private string? _editorError;

    partial void OnCheckedCountChanged(int value) => OnPropertyChanged(nameof(HasBulkSelection));

    partial void OnSearchTextChanged(string value) => ApplyFiltersIfNotSuppressed();
    partial void OnDateFromChanged(string value) => ApplyFiltersIfNotSuppressed();
    partial void OnDateToChanged(string value) => ApplyFiltersIfNotSuppressed();
    partial void OnFilterCategoryChanged(FilterOption? value) => ApplyFiltersIfNotSuppressed();
    partial void OnFilterAccountChanged(FilterOption? value) => ApplyFiltersIfNotSuppressed();
    partial void OnFilterTransfersOnlyChanged(bool value) => ApplyFiltersIfNotSuppressed();

    private void ApplyFiltersIfNotSuppressed()
    {
        if (!_suppressFilterRefresh)
            ApplyFilters();
    }

    partial void OnEditorCategoryChanged(Category? value)
    {
        if (value is not null && EditorTransferAccount is not null)
            EditorTransferAccount = null;
    }

    partial void OnEditorTransferAccountChanged(Account? value)
    {
        if (value is not null && EditorCategory is not null)
            EditorCategory = null;
    }

    public TransactionsViewModel(
        FinanceStore finance,
        SettingsStore settings,
        IDialogService dialogs,
        INotificationService notifications,
        INavigationService navigation,
        RulesViewModel rulesVm)
    {
        _finance = finance;
        _settings = settings;
        _dialogs = dialogs;
        _notifications = notifications;
        _navigation = navigation;
        _rulesVm = rulesVm;

        _finance.Changed += Refresh;
        _settings.Changed += Refresh;
        Refresh();
    }

    public override void OnNavigatedTo() => Refresh();

    private void Refresh()
    {
        Dispatcher.UIThread.Post(() =>
        {
            SyncCollections();
            ApplyFilters();
        });
    }

    private void SyncCollections()
    {
        _suppressFilterRefresh = true;
        try
        {
            var selFilterCatId = FilterCategory?.Id;
            var selFilterAccId = FilterAccount?.Id;
            var selBulkCatId = BulkCategory?.Id;

            Categories.Clear();
            foreach (var c in _finance.Categories.OrderBy(c => c.SortOrder)) Categories.Add(c);

            Accounts.Clear();
            foreach (var a in _finance.Accounts) Accounts.Add(a);

            FilterCategoryOptions.Clear();
            FilterCategoryOptions.Add(AllCategoriesOption);
            foreach (var c in Categories)
                FilterCategoryOptions.Add(new FilterOption(c.Id, c.Name));

            FilterAccountOptions.Clear();
            FilterAccountOptions.Add(AllAccountsOption);
            foreach (var a in Accounts)
                FilterAccountOptions.Add(new FilterOption(a.Id, a.Name));

            FilterCategory = FilterCategoryOptions.FirstOrDefault(o => o.Id == selFilterCatId) ?? AllCategoriesOption;
            FilterAccount = FilterAccountOptions.FirstOrDefault(o => o.Id == selFilterAccId) ?? AllAccountsOption;
            BulkCategory = Categories.FirstOrDefault(c => c.Id == selBulkCatId) ?? Categories.FirstOrDefault();
        }
        finally
        {
            _suppressFilterRefresh = false;
        }
    }

    private void ApplyFilters()
    {
        var accMap = _finance.Accounts.ToDictionary(a => a.Id, StringComparer.Ordinal);
        var catMap = _finance.Categories.ToDictionary(c => c.Id, StringComparer.Ordinal);
        var currency = _settings.Currency;
        var privacy = _settings.PrivacyMode;

        var activeTypes = new HashSet<CategoryType>();
        if (FilterIncome) activeTypes.Add(CategoryType.Income);
        if (FilterFixed) activeTypes.Add(CategoryType.Fixed);
        if (FilterCyclical) activeTypes.Add(CategoryType.Cyclical);
        if (FilterIrregular) activeTypes.Add(CategoryType.Irregular);

        var query = SearchText.Trim();
        var from = BankCsvParser.ParseDate(DateFrom);
        var to = BankCsvParser.ParseDate(DateTo);

        var filtered = new List<TransactionRowViewModel>();

        foreach (var t in _finance.Transactions.OrderByDescending(x => x.Date, StringComparer.Ordinal))
        {
            if (from is not null && string.CompareOrdinal(t.Date, from) < 0) continue;
            if (to is not null && string.CompareOrdinal(t.Date, to) > 0) continue;
            if (FilterAccount?.Id is not null && t.AccountId != FilterAccount.Id && t.TransferAccountId != FilterAccount.Id) continue;
            if (FilterTransfersOnly && string.IsNullOrWhiteSpace(t.TransferAccountId)) continue;
            if (FilterCategory?.Id is not null && t.CategoryId != FilterCategory.Id) continue;

            if (activeTypes.Count > 0)
            {
                if (string.IsNullOrWhiteSpace(t.CategoryId) || !catMap.TryGetValue(t.CategoryId, out var cat) || !activeTypes.Contains(cat.Type))
                    continue;
            }

            var row = new TransactionRowViewModel(t, accMap, catMap, currency, privacy);

            if (!string.IsNullOrEmpty(query))
            {
                bool hit =
                    row.Date.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    row.Description.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    row.AccountName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    row.CategoryName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    row.TransferAccountName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    row.AmountDisplay.Contains(query, StringComparison.OrdinalIgnoreCase);
                if (!hit) continue;
            }

            row.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(TransactionRowViewModel.IsChecked))
                    UpdateCheckedCount();
            };
            filtered.Add(row);
        }

        Rows.Clear();
        foreach (var r in filtered) Rows.Add(r);
        CheckedCount = 0;
        ResultSummary = $"{Rows.Count} of {_finance.Transactions.Count} transactions";
    }

    private void UpdateCheckedCount()
    {
        CheckedCount = Rows.Count(r => r.IsChecked);
    }

    [RelayCommand]
    private void ToggleTypeFilter(string typeName)
    {
        switch (typeName)
        {
            case "Income": FilterIncome = !FilterIncome; break;
            case "Fixed": FilterFixed = !FilterFixed; break;
            case "Cyclical": FilterCyclical = !FilterCyclical; break;
            case "Irregular": FilterIrregular = !FilterIrregular; break;
        }
        ApplyFilters();
    }

    [RelayCommand]
    private void ClearFilters()
    {
        _suppressFilterRefresh = true;
        try
        {
            SearchText = string.Empty;
            DateFrom = string.Empty;
            DateTo = string.Empty;
            FilterIncome = false;
            FilterFixed = false;
            FilterCyclical = false;
            FilterIrregular = false;
            FilterTransfersOnly = false;
            FilterCategory = AllCategoriesOption;
            FilterAccount = AllAccountsOption;
        }
        finally
        {
            _suppressFilterRefresh = false;
        }
        ApplyFilters();
    }

    public void InspectTransactionById(string transactionId)
    {
        ClearFilters();
        var match = Rows.FirstOrDefault(r => r.Transaction.Id == transactionId);
        if (match is not null)
        {
            SearchText = match.Transaction.Date;
            OpenEdit(match);
        }
    }

    public void ApplyDrillThroughFilter(
        string? dateFrom = null,
        string? dateTo = null,
        CategoryType? categoryType = null,
        string? categoryId = null)
    {
        if (FilterCategoryOptions.Count == 0 || FilterAccountOptions.Count == 0)
            SyncCollections();

        _suppressFilterRefresh = true;
        try
        {
            SearchText = string.Empty;
            DateFrom = dateFrom ?? string.Empty;
            DateTo = dateTo ?? string.Empty;
            FilterTransfersOnly = false;
            FilterAccount = AllAccountsOption;

            FilterIncome = categoryType == CategoryType.Income;
            FilterFixed = categoryType == CategoryType.Fixed;
            FilterCyclical = categoryType == CategoryType.Cyclical;
            FilterIrregular = categoryType == CategoryType.Irregular;

            FilterCategory = !string.IsNullOrWhiteSpace(categoryId)
                ? FilterCategoryOptions.FirstOrDefault(o => o.Id == categoryId) ?? AllCategoriesOption
                : AllCategoriesOption;
        }
        finally
        {
            _suppressFilterRefresh = false;
        }

        ApplyFilters();
    }

    [RelayCommand]
    private void OpenAdd()
    {
        EditingTransactionId = null;
        EditingGroupId = null;
        EditorTitle = "Add Transaction";
        EditorDate = DateTime.Now.ToString("yyyy-MM-dd");
        EditorAmount = string.Empty;
        EditorDescription = string.Empty;
        EditorAccount = _finance.DefaultAccount;
        EditorCategory = Categories.FirstOrDefault();
        EditorTransferAccount = null;
        EditorError = null;
        IsEditorOpen = true;
    }

    [RelayCommand]
    private void OpenEdit(TransactionRowViewModel row)
    {
        var t = row.Transaction;
        EditingTransactionId = t.Id;
        EditingGroupId = t.GroupId;
        EditorTitle = "Edit Transaction";
        EditorDate = t.Date;
        // Raw numeric value ONLY — never privacy-masked!
        EditorAmount = (t.Amount / 100m).ToString("0.00", CultureInfo.InvariantCulture);
        EditorDescription = t.Description;
        EditorAccount = Accounts.FirstOrDefault(a => a.Id == t.AccountId);
        EditorCategory = Categories.FirstOrDefault(c => c.Id == t.CategoryId);
        EditorTransferAccount = Accounts.FirstOrDefault(a => a.Id == t.TransferAccountId);
        EditorError = null;
        IsEditorOpen = true;
    }

    [RelayCommand]
    private void CancelEdit()
    {
        IsEditorOpen = false;
        EditorError = null;
    }

    [RelayCommand]
    private void SaveEdit()
    {
        var parsedDate = BankCsvParser.ParseDate(EditorDate);
        if (parsedDate is null)
        {
            EditorError = "Invalid date (expected YYYY-MM-DD).";
            return;
        }

        if (!decimal.TryParse(EditorAmount.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var amtDec))
        {
            EditorError = "Invalid amount (use decimal format like -24.50).";
            return;
        }

        if (EditorAccount is null)
        {
            EditorError = "Account is required.";
            return;
        }

        var txn = new Transaction
        {
            Id = EditingTransactionId ?? Guid.NewGuid().ToString(),
            Date = parsedDate,
            Amount = (long)Math.Round(amtDec * 100m, MidpointRounding.AwayFromZero),
            Description = EditorDescription.Trim(),
            AccountId = EditorAccount.Id,
            CategoryId = EditorCategory?.Id,
            TransferAccountId = EditorTransferAccount?.Id,
            GroupId = EditingGroupId
        };

        if (EditingTransactionId is null)
        {
            _finance.AddTransaction(txn);
            _notifications.ShowSuccess("Transaction Added", txn.Description);
        }
        else
        {
            _finance.UpdateTransaction(txn);
            _notifications.ShowSuccess("Transaction Updated", txn.Description);
        }

        IsEditorOpen = false;
    }

    [RelayCommand]
    private void DeleteRow(TransactionRowViewModel row)
    {
        var deleted = row.Transaction;
        _finance.DeleteTransaction(deleted.Id);
        _notifications.ShowUndo("Transaction Deleted", deleted.Description, () => _finance.AddTransaction(deleted));
    }

    [RelayCommand]
    private void CreateRuleFromRow(TransactionRowViewModel row)
    {
        _rulesVm.OpenCreateFromTransaction(row.Transaction);
        _navigation.NavigateTo(NavRoute.Rules);
    }

    [RelayCommand]
    private void ApplyBulkCategory()
    {
        if (BulkCategory is null) return;
        var selected = Rows.Where(r => r.IsChecked).Select(r => r.Transaction with
        {
            CategoryId = BulkCategory.Id,
            TransferAccountId = null
        }).ToList();

        if (selected.Count == 0) return;
        _finance.UpdateTransactions(selected);
        _notifications.ShowSuccess("Bulk Updated", $"Assigned '{BulkCategory.Name}' to {selected.Count} transactions.");
    }

    [RelayCommand]
    private async Task DeleteBulkSelectedAsync()
    {
        var selected = Rows.Where(r => r.IsChecked).Select(r => r.Transaction).ToList();
        if (selected.Count == 0) return;

        if (!await _dialogs.ConfirmAsync("Delete Selected", $"Delete {selected.Count} selected transactions?", "Delete All", isDanger: true))
            return;

        _finance.DeleteTransactions(selected.Select(t => t.Id));
        _notifications.ShowUndo("Transactions Deleted", $"Removed {selected.Count} transactions.", () => _finance.AddTransactions(selected));
    }

    [RelayCommand]
    private async Task OpenApplyRulesAsync()
    {
        var vm = new RulePreviewViewModel(_finance, _settings, isTriageSource: false);
        var modal = new RulePreviewModal(vm);
        await _dialogs.ShowModalAsync<object>(modal);

        if (!vm.Applied) return;

        var res = RulesEngine.ComputeTransactionsApply(vm.CurrentPreview, _finance.Transactions);
        if (res.TransactionsToUpdate.Count > 0)
            _finance.UpdateTransactions(res.TransactionsToUpdate);
        if (res.TransactionIdsToDelete.Count > 0)
            _finance.DeleteTransactions(res.TransactionIdsToDelete);

        _notifications.ShowSuccess("Rules Applied", $"Updated {res.TransactionsToUpdate.Count}, deleted {res.TransactionIdsToDelete.Count}.");
    }
}
