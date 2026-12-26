using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tally.App.Services;
using Tally.Core.Domain;
using Tally.Core.Models;
using Tally.Core.Stores;

namespace Tally.App.ViewModels;

public sealed class RuleLiveSampleRowViewModel
{
    public string Date { get; }
    public string Description { get; }
    public string AmountDisplay { get; }
    public IBrush AmountBrush { get; }
    public string SourceLabel { get; }
    public IBrush SourceBg { get; }
    public IBrush SourceFg { get; }

    public RuleLiveSampleRowViewModel(RuleLiveSample sample, string currency, bool privacyMode)
    {
        Date = sample.Date;
        Description = sample.Description;
        AmountDisplay = CurrencyFormatter.FormatCents(sample.Amount, currency, false, privacyMode);
        AmountBrush = sample.Amount >= 0
            ? new SolidColorBrush(Color.Parse("#2D8E50"))
            : new SolidColorBrush(Color.Parse("#E05252"));
        SourceLabel = sample.IsTriage ? "Triage" : "Ledger";
        SourceBg = sample.IsTriage
            ? new SolidColorBrush(Color.Parse("#1A2C3E"))
            : new SolidColorBrush(Color.Parse("#25262B"));
        SourceFg = sample.IsTriage
            ? new SolidColorBrush(Color.Parse("#5CB2F5"))
            : new SolidColorBrush(Color.Parse("#909296"));
    }
}

public sealed class RuleRowViewModel
{
    public Rule Rule { get; }
    public int Index { get; }
    public int Priority => Index + 1;
    public bool CanMoveUp { get; }
    public bool CanMoveDown { get; }

    public string Name => Rule.Name;
    public string ConditionsSummary { get; }
    public string ActionSummary { get; }
    public IBrush ActionBadgeBg { get; }
    public IBrush ActionBadgeFg { get; }

    public string MatchesSummary { get; }
    public IBrush MatchesBadgeBg { get; }
    public IBrush MatchesBadgeFg { get; }
    public string MatchesTooltip { get; }

    public RuleRowViewModel(
        Rule rule,
        int index,
        int totalCount,
        IReadOnlyDictionary<string, Category> catMap,
        IReadOnlyDictionary<string, Account> accMap,
        RuleDiagnostic? diagnostic,
        string currency,
        bool privacyMode)
    {
        Rule = rule;
        Index = index;
        CanMoveUp = index > 0;
        CanMoveDown = index < totalCount - 1;

        var conds = new List<string>();
        if (!string.IsNullOrWhiteSpace(rule.MatchPattern))
            conds.Add($"/{rule.MatchPattern}/i");
        if (rule.MatchMinAmount.HasValue)
            conds.Add($">= {CurrencyFormatter.FormatCents(rule.MatchMinAmount.Value, currency, false, privacyMode)}");
        if (rule.MatchMaxAmount.HasValue)
            conds.Add($"<= {CurrencyFormatter.FormatCents(rule.MatchMaxAmount.Value, currency, false, privacyMode)}");
        if (!string.IsNullOrWhiteSpace(rule.MatchMinDate))
            conds.Add($"from {rule.MatchMinDate}");
        if (!string.IsNullOrWhiteSpace(rule.MatchMaxDate))
            conds.Add($"to {rule.MatchMaxDate}");
        ConditionsSummary = string.Join(" · ", conds);

        if (rule.ActionDelete == true)
        {
            ActionSummary = "Delete";
            ActionBadgeBg = new SolidColorBrush(Color.Parse("#331B1B"));
            ActionBadgeFg = new SolidColorBrush(Color.Parse("#E06666"));
        }
        else if (!string.IsNullOrWhiteSpace(rule.ActionCategoryId))
        {
            var catName = catMap.TryGetValue(rule.ActionCategoryId, out var c) ? c.Name : "(Unknown)";
            ActionSummary = $"Category: {catName}";
            ActionBadgeBg = new SolidColorBrush(Color.Parse("#1A2C3E"));
            ActionBadgeFg = new SolidColorBrush(Color.Parse("#5CB2F5"));
        }
        else if (!string.IsNullOrWhiteSpace(rule.ActionTransferAccountId))
        {
            var accName = accMap.TryGetValue(rule.ActionTransferAccountId, out var a) ? a.Name : "(Unknown)";
            ActionSummary = $"Transfer: {accName}";
            ActionBadgeBg = new SolidColorBrush(Color.Parse("#192E22"));
            ActionBadgeFg = new SolidColorBrush(Color.Parse("#52C478"));
        }
        else
        {
            ActionSummary = "None";
            ActionBadgeBg = new SolidColorBrush(Color.Parse("#25262B"));
            ActionBadgeFg = new SolidColorBrush(Color.Parse("#909296"));
        }

        if (diagnostic is null)
        {
            MatchesSummary = "0";
            MatchesBadgeBg = new SolidColorBrush(Color.Parse("#25262B"));
            MatchesBadgeFg = new SolidColorBrush(Color.Parse("#909296"));
            MatchesTooltip = "No matches";
        }
        else if (diagnostic.IsCompletelyShadowed)
        {
            MatchesSummary = "Shadowed";
            MatchesBadgeBg = new SolidColorBrush(Color.Parse("#382B14"));
            MatchesBadgeFg = new SolidColorBrush(Color.Parse("#DFA638"));
            MatchesTooltip = $"All {diagnostic.RawTransactionMatches} match(es) are intercepted by higher-priority rule '{diagnostic.ShadowedByRuleName}'.";
        }
        else if (diagnostic.EffectiveTransactionMatches == 0 && diagnostic.EffectiveTriageMatches == 0)
        {
            MatchesSummary = "0";
            MatchesBadgeBg = new SolidColorBrush(Color.Parse("#25262B"));
            MatchesBadgeFg = new SolidColorBrush(Color.Parse("#6E7075"));
            MatchesTooltip = "Matches 0 transactions in ledger and 0 in triage.";
        }
        else
        {
            var triageSuffix = diagnostic.EffectiveTriageMatches > 0 ? $" (+{diagnostic.EffectiveTriageMatches}T)" : "";
            MatchesSummary = $"{diagnostic.EffectiveTransactionMatches}{triageSuffix}";
            MatchesBadgeBg = diagnostic.ShadowedCount > 0
                ? new SolidColorBrush(Color.Parse("#332C1E"))
                : new SolidColorBrush(Color.Parse("#25262B"));
            MatchesBadgeFg = diagnostic.ShadowedCount > 0
                ? new SolidColorBrush(Color.Parse("#DFA638"))
                : new SolidColorBrush(Color.Parse("#C1C2C5"));

            var tipParts = new List<string>
            {
                $"{diagnostic.EffectiveTransactionMatches} ledger match(es)"
            };
            if (diagnostic.EffectiveTriageMatches > 0)
                tipParts.Add($"{diagnostic.EffectiveTriageMatches} triage match(es)");
            if (diagnostic.ShadowedCount > 0)
                tipParts.Add($"{diagnostic.ShadowedCount} shadowed by '{diagnostic.ShadowedByRuleName}'");
            if (!string.IsNullOrWhiteSpace(diagnostic.LastMatchedDate))
                tipParts.Add($"last: {diagnostic.LastMatchedDate}");
            MatchesTooltip = string.Join(" · ", tipParts);
        }
    }
}

public sealed partial class RulesViewModel : ViewModelBase
{
    private readonly FinanceStore _finance;
    private readonly SettingsStore _settings;
    private readonly IDialogService _dialogs;
    private readonly INotificationService _notifications;

    public ObservableCollection<RuleRowViewModel> Rows { get; } = [];
    public ObservableCollection<Category> Categories { get; } = [];
    public ObservableCollection<Account> Accounts { get; } = [];
    public ObservableCollection<RuleLiveSampleRowViewModel> LivePreviewSamples { get; } = [];

    [ObservableProperty] private bool _isEditorOpen;
    [ObservableProperty] private string _editorTitle = "Add Rule";
    [ObservableProperty] private string? _editingRuleId;
    [ObservableProperty] private int _editingSortOrder;
    [ObservableProperty] private string _editorName = string.Empty;
    [ObservableProperty] private string _editorPattern = string.Empty;
    [ObservableProperty] private string _editorMinAmount = string.Empty;
    [ObservableProperty] private string _editorMaxAmount = string.Empty;
    [ObservableProperty] private string _editorMinDate = string.Empty;
    [ObservableProperty] private string _editorMaxDate = string.Empty;

    [ObservableProperty] private string _selectedActionType = "Category"; // Category | Transfer | Delete
    [ObservableProperty] private Category? _selectedActionCategory;
    [ObservableProperty] private Account? _selectedActionTransferAccount;
    [ObservableProperty] private string? _regexStatusText;
    [ObservableProperty] private bool _isRegexValid = true;
    [ObservableProperty] private string? _editorError;

    [ObservableProperty] private string _livePreviewSummary = "Enter a condition to preview matching transactions.";
    [ObservableProperty] private bool _hasLivePreviewSamples;

    public bool IsActionCategory => SelectedActionType == "Category";
    public bool IsActionTransfer => SelectedActionType == "Transfer";
    public bool IsActionDelete => SelectedActionType == "Delete";

    partial void OnSelectedActionTypeChanged(string value)
    {
        OnPropertyChanged(nameof(IsActionCategory));
        OnPropertyChanged(nameof(IsActionTransfer));
        OnPropertyChanged(nameof(IsActionDelete));
    }

    partial void OnEditorPatternChanged(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            IsRegexValid = true;
            RegexStatusText = null;
        }
        else
        {
            try
            {
                _ = new Regex(value, RegexOptions.IgnoreCase);
                IsRegexValid = true;
                RegexStatusText = "Valid regex";
            }
            catch (ArgumentException ex)
            {
                IsRegexValid = false;
                RegexStatusText = $"Invalid regex: {ex.Message}";
            }
        }
        UpdateLivePreview();
    }

    partial void OnEditorMinAmountChanged(string value) => UpdateLivePreview();
    partial void OnEditorMaxAmountChanged(string value) => UpdateLivePreview();
    partial void OnEditorMinDateChanged(string value) => UpdateLivePreview();
    partial void OnEditorMaxDateChanged(string value) => UpdateLivePreview();

    public RulesViewModel(
        FinanceStore finance,
        SettingsStore settings,
        IDialogService dialogs,
        INotificationService notifications)
    {
        _finance = finance;
        _settings = settings;
        _dialogs = dialogs;
        _notifications = notifications;

        _finance.Changed += Refresh;
        _settings.Changed += Refresh;
        Refresh();
    }

    public override void OnNavigatedTo() => Refresh();

    public void OpenCreateFromTransaction(Transaction txn)
    {
        RefreshCollections();
        EditingRuleId = null;
        EditorTitle = "Create Rule from Transaction";
        EditorName = txn.Description.Length > 32 ? txn.Description[..32].Trim() : txn.Description.Trim();
        EditorPattern = Regex.Escape(txn.Description.Trim());
        EditorMinAmount = string.Empty;
        EditorMaxAmount = string.Empty;
        EditorMinDate = string.Empty;
        EditorMaxDate = string.Empty;

        if (!string.IsNullOrWhiteSpace(txn.TransferAccountId))
        {
            SelectedActionType = "Transfer";
            SelectedActionTransferAccount = Accounts.FirstOrDefault(a => a.Id == txn.TransferAccountId);
            SelectedActionCategory = Categories.FirstOrDefault();
        }
        else
        {
            SelectedActionType = "Category";
            SelectedActionCategory = Categories.FirstOrDefault(c => c.Id == txn.CategoryId) ?? Categories.FirstOrDefault();
            SelectedActionTransferAccount = Accounts.FirstOrDefault();
        }

        EditorError = null;
        IsEditorOpen = true;
        UpdateLivePreview();
    }

    public void OpenCreateFromTriage(TriageTransaction item, string? selectedCategoryId, string? selectedTransferAccountId)
    {
        RefreshCollections();
        EditingRuleId = null;
        EditorTitle = "Create Rule from Triage";
        EditorName = item.Description.Length > 32 ? item.Description[..32].Trim() : item.Description.Trim();
        EditorPattern = Regex.Escape(item.Description.Trim());
        EditorMinAmount = string.Empty;
        EditorMaxAmount = string.Empty;
        EditorMinDate = string.Empty;
        EditorMaxDate = string.Empty;

        if (!string.IsNullOrWhiteSpace(selectedTransferAccountId))
        {
            SelectedActionType = "Transfer";
            SelectedActionTransferAccount = Accounts.FirstOrDefault(a => a.Id == selectedTransferAccountId);
            SelectedActionCategory = Categories.FirstOrDefault();
        }
        else
        {
            SelectedActionType = "Category";
            SelectedActionCategory = Categories.FirstOrDefault(c => c.Id == selectedCategoryId) ?? Categories.FirstOrDefault();
            SelectedActionTransferAccount = Accounts.FirstOrDefault();
        }

        EditorError = null;
        IsEditorOpen = true;
        UpdateLivePreview();
    }

    private void Refresh()
    {
        Dispatcher.UIThread.Post(() =>
        {
            RefreshCollections();
            var catMap = _finance.Categories.ToDictionary(c => c.Id, StringComparer.Ordinal);
            var accMap = _finance.Accounts.ToDictionary(a => a.Id, StringComparer.Ordinal);
            var ordered = _finance.Rules.OrderBy(r => r.SortOrder).ToList();
            var diags = RulesEngine.ComputeDiagnostics(ordered, _finance.Transactions, _finance.TriageTransactions);
            var currency = _settings.Currency;
            var privacy = _settings.PrivacyMode;

            Rows.Clear();
            for (int i = 0; i < ordered.Count; i++)
            {
                diags.TryGetValue(ordered[i].Id, out var diag);
                Rows.Add(new RuleRowViewModel(ordered[i], i, ordered.Count, catMap, accMap, diag, currency, privacy));
            }

            if (IsEditorOpen)
            {
                UpdateLivePreview();
            }
        });
    }

    private void RefreshCollections()
    {
        var selCatId = SelectedActionCategory?.Id;
        var selAccId = SelectedActionTransferAccount?.Id;

        Categories.Clear();
        foreach (var c in _finance.Categories.OrderBy(c => c.SortOrder)) Categories.Add(c);

        Accounts.Clear();
        foreach (var a in _finance.Accounts) Accounts.Add(a);

        SelectedActionCategory = Categories.FirstOrDefault(c => c.Id == selCatId) ?? Categories.FirstOrDefault();
        SelectedActionTransferAccount = Accounts.FirstOrDefault(a => a.Id == selAccId) ?? Accounts.FirstOrDefault();
    }

    private void UpdateLivePreview()
    {
        LivePreviewSamples.Clear();
        HasLivePreviewSamples = false;

        if (!IsEditorOpen) return;

        if (!IsRegexValid)
        {
            LivePreviewSummary = "Fix the regex syntax error to preview matches.";
            return;
        }

        long? minAmt = null;
        if (!string.IsNullOrWhiteSpace(EditorMinAmount))
        {
            if (!decimal.TryParse(EditorMinAmount.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var d))
            {
                LivePreviewSummary = "Invalid Min Amount format.";
                return;
            }
            minAmt = (long)Math.Round(d * 100m, MidpointRounding.AwayFromZero);
        }

        long? maxAmt = null;
        if (!string.IsNullOrWhiteSpace(EditorMaxAmount))
        {
            if (!decimal.TryParse(EditorMaxAmount.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var d))
            {
                LivePreviewSummary = "Invalid Max Amount format.";
                return;
            }
            maxAmt = (long)Math.Round(d * 100m, MidpointRounding.AwayFromZero);
        }

        string? minDate = null;
        if (!string.IsNullOrWhiteSpace(EditorMinDate))
        {
            minDate = BankCsvParser.ParseDate(EditorMinDate);
            if (minDate is null)
            {
                LivePreviewSummary = "Invalid Min Date (expected YYYY-MM-DD).";
                return;
            }
        }

        string? maxDate = null;
        if (!string.IsNullOrWhiteSpace(EditorMaxDate))
        {
            maxDate = BankCsvParser.ParseDate(EditorMaxDate);
            if (maxDate is null)
            {
                LivePreviewSummary = "Invalid Max Date (expected YYYY-MM-DD).";
                return;
            }
        }

        bool hasAnyCondition =
            !string.IsNullOrWhiteSpace(EditorPattern) ||
            minAmt.HasValue || maxAmt.HasValue ||
            minDate is not null || maxDate is not null;

        if (!hasAnyCondition)
        {
            LivePreviewSummary = "Enter a regex, amount, or date condition to preview matches.";
            return;
        }

        var candidate = new Rule
        {
            Id = EditingRuleId ?? "preview",
            Name = EditorName,
            MatchPattern = string.IsNullOrWhiteSpace(EditorPattern) ? null : EditorPattern,
            MatchMinAmount = minAmt,
            MatchMaxAmount = maxAmt,
            MatchMinDate = minDate,
            MatchMaxDate = maxDate
        };

        var preview = RulesEngine.PreviewSingleRuleLive(
            candidate,
            _finance.Transactions,
            _finance.TriageTransactions,
            maxSamples: 4);

        if (preview.TransactionMatchCount == 0 && preview.TriageMatchCount == 0)
        {
            LivePreviewSummary = "Matches 0 transactions (0 in ledger, 0 in triage).";
            return;
        }

        LivePreviewSummary = $"Matches {preview.TransactionMatchCount} transaction{(preview.TransactionMatchCount == 1 ? "" : "s")} in ledger · {preview.TriageMatchCount} in triage";

        var currency = _settings.Currency;
        var privacy = _settings.PrivacyMode;
        foreach (var sample in preview.Samples)
        {
            LivePreviewSamples.Add(new RuleLiveSampleRowViewModel(sample, currency, privacy));
        }
        HasLivePreviewSamples = LivePreviewSamples.Count > 0;
    }

    [RelayCommand]
    private void SetActionType(string type) => SelectedActionType = type;

    public void MoveRule(int fromIndex, int toIndex)
    {
        var ids = Rows.Select(r => r.Rule.Id).ToList();
        if (fromIndex < 0 || fromIndex >= ids.Count || toIndex < 0 || toIndex >= ids.Count || fromIndex == toIndex)
            return;

        var id = ids[fromIndex];
        ids.RemoveAt(fromIndex);
        ids.Insert(toIndex, id);
        _finance.ReorderRules(ids);
    }

    [RelayCommand]
    private void OpenAdd()
    {
        RefreshCollections();
        EditingRuleId = null;
        EditorTitle = "Add Rule";
        EditorName = string.Empty;
        EditorPattern = string.Empty;
        EditorMinAmount = string.Empty;
        EditorMaxAmount = string.Empty;
        EditorMinDate = string.Empty;
        EditorMaxDate = string.Empty;
        SelectedActionType = "Category";
        SelectedActionCategory = Categories.FirstOrDefault();
        SelectedActionTransferAccount = Accounts.FirstOrDefault();
        EditorError = null;
        IsEditorOpen = true;
        UpdateLivePreview();
    }

    [RelayCommand]
    private void OpenEdit(RuleRowViewModel row)
    {
        RefreshCollections();
        var r = row.Rule;
        EditingRuleId = r.Id;
        EditingSortOrder = r.SortOrder;
        EditorTitle = "Edit Rule";
        EditorName = r.Name;
        EditorPattern = r.MatchPattern ?? string.Empty;
        // Raw numeric values ONLY — never privacy-masked!
        EditorMinAmount = r.MatchMinAmount.HasValue ? (r.MatchMinAmount.Value / 100m).ToString("0.00", CultureInfo.InvariantCulture) : string.Empty;
        EditorMaxAmount = r.MatchMaxAmount.HasValue ? (r.MatchMaxAmount.Value / 100m).ToString("0.00", CultureInfo.InvariantCulture) : string.Empty;
        EditorMinDate = r.MatchMinDate ?? string.Empty;
        EditorMaxDate = r.MatchMaxDate ?? string.Empty;

        if (r.ActionDelete == true)
        {
            SelectedActionType = "Delete";
        }
        else if (!string.IsNullOrWhiteSpace(r.ActionTransferAccountId))
        {
            SelectedActionType = "Transfer";
            SelectedActionTransferAccount = Accounts.FirstOrDefault(a => a.Id == r.ActionTransferAccountId);
        }
        else
        {
            SelectedActionType = "Category";
            SelectedActionCategory = Categories.FirstOrDefault(c => c.Id == r.ActionCategoryId);
        }

        EditorError = null;
        IsEditorOpen = true;
        UpdateLivePreview();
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
        long? minAmt = null;
        if (!string.IsNullOrWhiteSpace(EditorMinAmount))
        {
            if (!decimal.TryParse(EditorMinAmount.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var d))
            {
                EditorError = "Invalid Min Amount (use decimal format like -100.00).";
                return;
            }
            minAmt = (long)Math.Round(d * 100m, MidpointRounding.AwayFromZero);
        }

        long? maxAmt = null;
        if (!string.IsNullOrWhiteSpace(EditorMaxAmount))
        {
            if (!decimal.TryParse(EditorMaxAmount.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var d))
            {
                EditorError = "Invalid Max Amount (use decimal format like 500.00).";
                return;
            }
            maxAmt = (long)Math.Round(d * 100m, MidpointRounding.AwayFromZero);
        }

        string? minDate = null;
        if (!string.IsNullOrWhiteSpace(EditorMinDate))
        {
            minDate = BankCsvParser.ParseDate(EditorMinDate);
            if (minDate is null)
            {
                EditorError = "Invalid Min Date (expected YYYY-MM-DD).";
                return;
            }
        }

        string? maxDate = null;
        if (!string.IsNullOrWhiteSpace(EditorMaxDate))
        {
            maxDate = BankCsvParser.ParseDate(EditorMaxDate);
            if (maxDate is null)
            {
                EditorError = "Invalid Max Date (expected YYYY-MM-DD).";
                return;
            }
        }

        var candidate = new Rule
        {
            Id = EditingRuleId ?? Guid.NewGuid().ToString(),
            Name = EditorName.Trim(),
            SortOrder = EditingSortOrder,
            MatchPattern = string.IsNullOrWhiteSpace(EditorPattern) ? null : EditorPattern,
            MatchMinAmount = minAmt,
            MatchMaxAmount = maxAmt,
            MatchMinDate = minDate,
            MatchMaxDate = maxDate,
            ActionCategoryId = SelectedActionType == "Category" ? SelectedActionCategory?.Id : null,
            ActionTransferAccountId = SelectedActionType == "Transfer" ? SelectedActionTransferAccount?.Id : null,
            ActionDelete = SelectedActionType == "Delete" ? true : null
        };

        var validationErr = RulesEngine.ValidateRule(candidate);
        if (validationErr is not null)
        {
            EditorError = validationErr;
            return;
        }

        if (EditingRuleId is null)
        {
            _finance.AddRule(candidate);
            _notifications.ShowSuccess("Rule Added", $"Created rule '{candidate.Name}'.");
        }
        else
        {
            _finance.UpdateRule(candidate);
            _notifications.ShowSuccess("Rule Updated", $"Saved changes to '{candidate.Name}'.");
        }

        IsEditorOpen = false;
    }

    [RelayCommand]
    private async Task DeleteAsync(RuleRowViewModel row)
    {
        if (!await _dialogs.ConfirmAsync("Delete Rule", $"Delete rule '{row.Name}'?", "Delete", isDanger: true))
        {
            return;
        }

        var deleted = row.Rule;
        _finance.DeleteRule(deleted.Id);
        _notifications.ShowUndo("Rule Deleted", $"Removed '{deleted.Name}'.", () => _finance.AddRule(deleted));
    }
}
