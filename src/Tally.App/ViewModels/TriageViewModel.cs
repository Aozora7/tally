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

public sealed class TriageRowViewModel
{
    public TriageTransaction Item { get; }
    public string Date => Item.Date;
    public string Description => Item.Description;
    public long AmountCents => Item.Amount;
    public string AmountDisplay { get; }
    public IBrush AmountBrush { get; }

    public TriageRowViewModel(TriageTransaction item, string currency, bool privacyMode)
    {
        Item = item;
        AmountDisplay = CurrencyFormatter.FormatCents(item.Amount, currency, false, privacyMode);
        AmountBrush = item.Amount >= 0
            ? new SolidColorBrush(Color.Parse("#2D8E50"))
            : new SolidColorBrush(Color.Parse("#E05252"));
    }
}

public sealed class TriageSuggestionChipViewModel
{
    public TriageSuggestion Suggestion { get; }
    public string Label => $"{Suggestion.TargetName} · {Suggestion.Reason}";

    public TriageSuggestionChipViewModel(TriageSuggestion suggestion)
    {
        Suggestion = suggestion;
    }
}

public sealed partial class PillOptionViewModel : ObservableObject
{
    public string? Id { get; }
    public string Label { get; }
    [ObservableProperty] private bool _isSelected;

    public PillOptionViewModel(string? id, string label, bool isSelected = false)
    {
        Id = id;
        Label = label;
        _isSelected = isSelected;
    }
}

public sealed partial class SplitPartViewModel : ObservableObject
{
    private readonly Action<SplitPartViewModel> _onChanged;

    [ObservableProperty] private string _amountText = string.Empty;
    [ObservableProperty] private string _description = string.Empty;
    [ObservableProperty] private Category? _selectedCategory;
    [ObservableProperty] private Account? _selectedTransferAccount;

    public bool SuppressAutoBalance { get; set; }

    public SplitPartViewModel(Action<SplitPartViewModel> onChanged)
    {
        _onChanged = onChanged;
    }

    partial void OnAmountTextChanged(string value) => _onChanged(this);

    partial void OnSelectedCategoryChanged(Category? value)
    {
        if (value is not null && SelectedTransferAccount is not null)
        {
            SelectedTransferAccount = null;
        }
        _onChanged(this);
    }

    partial void OnSelectedTransferAccountChanged(Account? value)
    {
        if (value is not null && SelectedCategory is not null)
        {
            SelectedCategory = null;
        }
        _onChanged(this);
    }

    public bool TryGetAmountCents(out long cents)
    {
        cents = 0;
        if (!decimal.TryParse(AmountText.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var val))
            return false;
        cents = (long)Math.Round(val * 100m, MidpointRounding.AwayFromZero);
        return true;
    }
}

public sealed partial class TriageViewModel : ViewModelBase
{
    private readonly FinanceStore _finance;
    private readonly SettingsStore _settings;
    private readonly IDialogService _dialogs;
    private readonly INotificationService _notifications;
    private readonly INavigationService _navigation;
    private readonly RulesViewModel _rulesVm;

    public ObservableCollection<TriageRowViewModel> Rows { get; } = [];
    public ObservableCollection<PillOptionViewModel> AccountPills { get; } = [];
    public ObservableCollection<PillOptionViewModel> CategoryPills { get; } = [];
    public ObservableCollection<PillOptionViewModel> TransferPills { get; } = [];
    public ObservableCollection<TriageSuggestionChipViewModel> Suggestions { get; } = [];

    public ObservableCollection<Category> AvailableCategories { get; } = [];
    public ObservableCollection<Account> AvailableAccounts { get; } = [];
    public ObservableCollection<SplitPartViewModel> SplitParts { get; } = [];

    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private TriageRowViewModel? _selectedRow;
    [ObservableProperty] private string _headerTitle = "Triage (0 remaining)";
    [ObservableProperty] private string _remainingLabel = "0 transactions remaining";

    // Detail editor fields
    [ObservableProperty] private string _editDate = string.Empty;
    [ObservableProperty] private string _editDescription = string.Empty;
    [ObservableProperty] private string _selectedAmountDisplay = string.Empty;
    [ObservableProperty] private IBrush _selectedAmountBrush = Brushes.White;

    [ObservableProperty] private string? _selectedAccountId;
    [ObservableProperty] private string? _selectedCategoryId;
    [ObservableProperty] private string? _selectedTransferAccountId;

    [ObservableProperty] private bool _isSplitMode;
    [ObservableProperty] private string _splitRemainingText = string.Empty;
    [ObservableProperty] private bool _isSplitBalanced;
    [ObservableProperty] private string? _validationMessage;
    [ObservableProperty] private bool _canSave;
    [ObservableProperty] private bool _hasSuggestions;

    public bool HasSelection => SelectedRow is not null;

    public TriageViewModel(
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

    partial void OnSearchTextChanged(string value) => Refresh();

    partial void OnSelectedRowChanged(TriageRowViewModel? value)
    {
        OnPropertyChanged(nameof(HasSelection));
        LoadSelectedItemIntoEditor(value);
    }

    private void Refresh()
    {
        Dispatcher.UIThread.Post(() =>
        {
            var prevSelectedId = SelectedRow?.Item.Id;
            var currency = _settings.Currency;
            var privacy = _settings.PrivacyMode;

            // Rebuild option pills & collections
            AvailableCategories.Clear();
            foreach (var c in _finance.Categories.OrderBy(c => c.SortOrder)) AvailableCategories.Add(c);

            AvailableAccounts.Clear();
            foreach (var a in _finance.Accounts) AvailableAccounts.Add(a);

            var defaultAccId = SelectedAccountId ?? _finance.DefaultAccount?.Id;
            if (defaultAccId is null || !_finance.Accounts.Any(a => a.Id == defaultAccId))
                defaultAccId = _finance.DefaultAccount?.Id;
            SelectedAccountId = defaultAccId;

            RebuildPills();

            var query = SearchText.Trim();
            var items = _finance.TriageTransactions
                .Where(t => string.IsNullOrEmpty(query) ||
                            t.Description.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                            t.Date.Contains(query, StringComparison.OrdinalIgnoreCase))
                .OrderBy(t => t.Date, StringComparer.Ordinal)
                .ToList();

            int totalRemaining = _finance.TriageTransactions.Count;
            HeaderTitle = $"Triage ({totalRemaining} remaining)";
            RemainingLabel = $"{totalRemaining} transaction{(totalRemaining == 1 ? "" : "s")} remaining";

            Rows.Clear();
            foreach (var item in items)
            {
                Rows.Add(new TriageRowViewModel(item, currency, privacy));
            }

            SelectedRow = Rows.FirstOrDefault(r => r.Item.Id == prevSelectedId) ?? Rows.FirstOrDefault();
            UpdateSuggestions();
        });
    }

    private void RebuildPills()
    {
        AccountPills.Clear();
        foreach (var a in _finance.Accounts)
            AccountPills.Add(new PillOptionViewModel(a.Id, a.Name, a.Id == SelectedAccountId));

        CategoryPills.Clear();
        CategoryPills.Add(new PillOptionViewModel(null, "None", SelectedCategoryId is null));
        foreach (var c in _finance.Categories.OrderBy(c => c.SortOrder))
            CategoryPills.Add(new PillOptionViewModel(c.Id, c.Name, c.Id == SelectedCategoryId));

        TransferPills.Clear();
        TransferPills.Add(new PillOptionViewModel(null, "None", SelectedTransferAccountId is null));
        foreach (var a in _finance.Accounts)
            TransferPills.Add(new PillOptionViewModel(a.Id, a.Name, a.Id == SelectedTransferAccountId));
    }

    private void LoadSelectedItemIntoEditor(TriageRowViewModel? row)
    {
        IsSplitMode = false;
        SplitParts.Clear();
        SelectedCategoryId = null;
        SelectedTransferAccountId = null;

        if (row is null)
        {
            EditDate = string.Empty;
            EditDescription = string.Empty;
            SelectedAmountDisplay = string.Empty;
            ValidationMessage = null;
            CanSave = false;
            Suggestions.Clear();
            HasSuggestions = false;
            SyncPillSelection();
            return;
        }

        EditDate = row.Date;
        EditDescription = row.Description;
        SelectedAmountDisplay = row.AmountDisplay;
        SelectedAmountBrush = row.AmountBrush;

        if (SelectedAccountId is null)
            SelectedAccountId = _finance.DefaultAccount?.Id;

        SyncPillSelection();
        UpdateSuggestions();
        Validate();
    }

    private void UpdateSuggestions()
    {
        Suggestions.Clear();
        if (SelectedRow is null)
        {
            HasSuggestions = false;
            return;
        }

        var suggested = TriageSuggestionEngine.Suggest(
            SelectedRow.Item,
            _finance.Transactions,
            _finance.Categories,
            _finance.Accounts,
            _finance.Rules,
            maxSuggestions: 3);

        foreach (var s in suggested)
        {
            Suggestions.Add(new TriageSuggestionChipViewModel(s));
        }

        HasSuggestions = Suggestions.Count > 0;
    }

    [RelayCommand]
    private void ApplySuggestion(TriageSuggestionChipViewModel chip)
    {
        if (chip.Suggestion.Kind == TriageSuggestionKind.Category)
        {
            SelectedCategoryId = chip.Suggestion.TargetId;
            SelectedTransferAccountId = null;
        }
        else
        {
            SelectedTransferAccountId = chip.Suggestion.TargetId;
            SelectedCategoryId = null;
        }

        SyncPillSelection();
        Validate();
    }

    [RelayCommand]
    private void CreateRuleFromCurrent()
    {
        if (SelectedRow is null) return;
        var currentItem = SelectedRow.Item with { Description = EditDescription.Trim() };
        _rulesVm.OpenCreateFromTriage(currentItem, SelectedCategoryId, SelectedTransferAccountId);
        _navigation.NavigateTo(NavRoute.Rules);
    }

    private void SyncPillSelection()
    {
        foreach (var p in AccountPills) p.IsSelected = p.Id == SelectedAccountId;
        foreach (var p in CategoryPills) p.IsSelected = p.Id == SelectedCategoryId;
        foreach (var p in TransferPills) p.IsSelected = p.Id == SelectedTransferAccountId;
    }

    [RelayCommand]
    private void SelectAccountPill(PillOptionViewModel pill)
    {
        SelectedAccountId = pill.Id;
        SyncPillSelection();
        Validate();
    }

    [RelayCommand]
    private void SelectCategoryPill(PillOptionViewModel pill)
    {
        SelectedCategoryId = pill.Id;
        if (pill.Id is not null) SelectedTransferAccountId = null;
        SyncPillSelection();
        Validate();
    }

    [RelayCommand]
    private void SelectTransferPill(PillOptionViewModel pill)
    {
        SelectedTransferAccountId = pill.Id;
        if (pill.Id is not null) SelectedCategoryId = null;
        SyncPillSelection();
        Validate();
    }

    [RelayCommand]
    private void ToggleSplitMode()
    {
        if (SelectedRow is null) return;

        IsSplitMode = !IsSplitMode;
        SplitParts.Clear();

        if (IsSplitMode)
        {
            // Immediately initialize 2 parts using raw long cents (never privacy-masked!)
            long total = SelectedRow.AmountCents;
            long firstHalf = total / 2;
            long secondHalf = total - firstHalf;

            var p1 = new SplitPartViewModel(OnSplitPartChanged)
            {
                SuppressAutoBalance = true,
                AmountText = (firstHalf / 100m).ToString("0.00", CultureInfo.InvariantCulture),
                Description = EditDescription
            };
            p1.SuppressAutoBalance = false;

            var p2 = new SplitPartViewModel(OnSplitPartChanged)
            {
                SuppressAutoBalance = true,
                AmountText = (secondHalf / 100m).ToString("0.00", CultureInfo.InvariantCulture),
                Description = EditDescription
            };
            p2.SuppressAutoBalance = false;

            SplitParts.Add(p1);
            SplitParts.Add(p2);
        }

        Validate();
    }

    [RelayCommand]
    private void AddSplitPart()
    {
        if (SelectedRow is null) return;
        var p = new SplitPartViewModel(OnSplitPartChanged)
        {
            AmountText = "0.00",
            Description = EditDescription
        };
        SplitParts.Add(p);
        Validate();
    }

    [RelayCommand]
    private void RemoveSplitPart(SplitPartViewModel part)
    {
        if (SplitParts.Count <= 2) return;
        SplitParts.Remove(part);
        Validate();
    }

    private void OnSplitPartChanged(SplitPartViewModel changedPart)
    {
        if (SelectedRow is null || changedPart.SuppressAutoBalance) return;

        // 2-way auto-balance when exactly 2 parts exist
        if (SplitParts.Count == 2 && changedPart == SplitParts[0] && changedPart.TryGetAmountCents(out var firstCents))
        {
            long remainder = SelectedRow.AmountCents - firstCents;
            var other = SplitParts[1];
            other.SuppressAutoBalance = true;
            other.AmountText = (remainder / 100m).ToString("0.00", CultureInfo.InvariantCulture);
            other.SuppressAutoBalance = false;
        }

        Validate();
    }

    private void Validate()
    {
        if (SelectedRow is null)
        {
            ValidationMessage = null;
            CanSave = false;
            return;
        }

        if (string.IsNullOrWhiteSpace(SelectedAccountId))
        {
            ValidationMessage = "Select an account first.";
            CanSave = false;
            return;
        }

        if (BankCsvParser.ParseDate(EditDate) is null)
        {
            ValidationMessage = "Invalid date (expected YYYY-MM-DD).";
            CanSave = false;
            return;
        }

        if (!IsSplitMode)
        {
            if (SelectedCategoryId is null && SelectedTransferAccountId is null)
            {
                ValidationMessage = "Must have either a category or transfer";
                CanSave = false;
                return;
            }

            ValidationMessage = null;
            CanSave = true;
            return;
        }

        // Split mode validation
        long sum = 0;
        foreach (var p in SplitParts)
        {
            if (!p.TryGetAmountCents(out var c))
            {
                IsSplitBalanced = false;
                SplitRemainingText = "Invalid part amount";
                ValidationMessage = "All split parts must have valid numeric amounts.";
                CanSave = false;
                return;
            }
            sum += c;
        }

        long diff = SelectedRow.AmountCents - sum;
        IsSplitBalanced = diff == 0;
        SplitRemainingText = diff == 0
            ? "Balanced (0.00 remaining)"
            : $"Remaining: {CurrencyFormatter.FormatCents(diff, _settings.Currency, false, _settings.PrivacyMode)}";

        if (!IsSplitBalanced)
        {
            ValidationMessage = "Split amounts must equal the original transaction amount.";
            CanSave = false;
            return;
        }

        if (SplitParts.Any(p => p.SelectedCategory is null && p.SelectedTransferAccount is null))
        {
            ValidationMessage = "Every split part must have a category or transfer.";
            CanSave = false;
            return;
        }

        ValidationMessage = null;
        CanSave = true;
    }

    [RelayCommand]
    private void SaveCurrent()
    {
        Validate();
        if (!CanSave || SelectedRow is null || SelectedAccountId is null) return;

        var parsedDate = BankCsvParser.ParseDate(EditDate)!;
        var item = SelectedRow.Item;
        int currentIndex = Rows.IndexOf(SelectedRow);

        if (!IsSplitMode)
        {
            var txn = new Transaction
            {
                Id = Guid.NewGuid().ToString(),
                Date = parsedDate,
                Amount = item.Amount,
                Description = EditDescription.Trim(),
                AccountId = SelectedAccountId,
                CategoryId = SelectedCategoryId,
                TransferAccountId = SelectedTransferAccountId
            };
            _finance.AddTransaction(txn);
        }
        else
        {
            var groupId = Guid.NewGuid().ToString();
            var txns = new List<Transaction>(SplitParts.Count);
            foreach (var p in SplitParts)
            {
                p.TryGetAmountCents(out var cents);
                txns.Add(new Transaction
                {
                    Id = Guid.NewGuid().ToString(),
                    Date = parsedDate,
                    Amount = cents,
                    Description = string.IsNullOrWhiteSpace(p.Description) ? EditDescription.Trim() : p.Description.Trim(),
                    AccountId = SelectedAccountId,
                    CategoryId = p.SelectedCategory?.Id,
                    TransferAccountId = p.SelectedTransferAccount?.Id,
                    GroupId = groupId
                });
            }
            _finance.AddTransactions(txns);
        }

        _finance.DeleteTriageTransactions([item.Id]);

        // Advance to next row after refresh
        Dispatcher.UIThread.Post(() =>
        {
            if (Rows.Count > 0)
            {
                int nextIdx = Math.Clamp(currentIndex, 0, Rows.Count - 1);
                SelectedRow = Rows[nextIdx];
            }
        });
    }

    [RelayCommand]
    private void DeleteCurrent()
    {
        if (SelectedRow is null) return;
        var deleted = SelectedRow.Item;
        int currentIndex = Rows.IndexOf(SelectedRow);

        _finance.DeleteTriageTransactions([deleted.Id]);
        _notifications.ShowUndo("Triage Item Discarded", deleted.Description, () => _finance.AddTriageTransactions([deleted]));

        Dispatcher.UIThread.Post(() =>
        {
            if (Rows.Count > 0)
            {
                int nextIdx = Math.Clamp(currentIndex, 0, Rows.Count - 1);
                SelectedRow = Rows[nextIdx];
            }
        });
    }

    [RelayCommand]
    private void SelectNextRow()
    {
        if (Rows.Count == 0) return;
        int idx = SelectedRow is null ? -1 : Rows.IndexOf(SelectedRow);
        if (idx < Rows.Count - 1) SelectedRow = Rows[idx + 1];
    }

    [RelayCommand]
    private void SelectPreviousRow()
    {
        if (Rows.Count == 0) return;
        int idx = SelectedRow is null ? Rows.Count : Rows.IndexOf(SelectedRow);
        if (idx > 0) SelectedRow = Rows[idx - 1];
    }

    [RelayCommand]
    private async Task OpenApplyRulesAsync()
    {
        var vm = new RulePreviewViewModel(_finance, _settings, isTriageSource: true);
        var modal = new RulePreviewModal(vm);
        await _dialogs.ShowModalAsync<object>(modal);

        if (!vm.Applied || vm.SelectedAccount is null) return;

        var res = RulesEngine.ComputeTriageApply(
            vm.CurrentPreview,
            _finance.TriageTransactions,
            _finance.Transactions,
            vm.SelectedAccount.Id);

        if (res.TransactionsToAdd.Count > 0)
            _finance.AddTransactions(res.TransactionsToAdd);
        if (res.TriageIdsToDelete.Count > 0)
            _finance.DeleteTriageTransactions(res.TriageIdsToDelete);

        var dupNote = res.SkippedDuplicates > 0 ? $" ({res.SkippedDuplicates} duplicate(s) skipped)" : "";
        _notifications.ShowSuccess("Rules Applied", $"Processed {res.TriageIdsToDelete.Count} triage item(s){dupNote}.");
    }
}
