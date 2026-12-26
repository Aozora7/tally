using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tally.Core.Domain;
using Tally.Core.Models;
using Tally.Core.Stores;

namespace Tally.App.ViewModels.Modals;

public sealed partial class SelectableRuleViewModel : ObservableObject
{
    public Rule Rule { get; }
    public string Name => Rule.Name;
    [ObservableProperty] private bool _isSelected = true;

    public SelectableRuleViewModel(Rule rule) => Rule = rule;
}

public sealed class RuleDiffRowViewModel
{
    public string Date { get; }
    public long AmountCents { get; }
    public string Description { get; }
    public string AmountDisplay { get; }
    public IBrush AmountBrush { get; }
    public string RuleName { get; }
    public string ChangeSummary { get; }
    public IBrush ChangeBrush { get; }

    public RuleDiffRowViewModel(
        RulePreviewItem item,
        IReadOnlyDictionary<string, Category> catMap,
        IReadOnlyDictionary<string, Account> accMap,
        string currency,
        bool privacyMode)
    {
        Date = item.Date;
        AmountCents = item.Amount;
        Description = item.Description;
        AmountDisplay = CurrencyFormatter.FormatCents(item.Amount, currency, false, privacyMode);
        AmountBrush = item.Amount >= 0
            ? new SolidColorBrush(Color.Parse("#2D8E50"))
            : new SolidColorBrush(Color.Parse("#E05252"));
        RuleName = item.MatchedRule.Name;

        var parts = new List<string>();
        bool isDelete = false;
        foreach (var ch in item.Changes)
        {
            switch (ch.Field)
            {
                case RuleChangeField.Delete:
                    parts.Add("DELETE");
                    isDelete = true;
                    break;
                case RuleChangeField.CategoryId:
                    var oldCat = ch.OldValue is not null && catMap.TryGetValue(ch.OldValue, out var oc) ? oc.Name : "(none)";
                    var newCat = ch.NewValue is not null && catMap.TryGetValue(ch.NewValue, out var nc) ? nc.Name : "(none)";
                    parts.Add($"Category: {oldCat} → {newCat}");
                    break;
                case RuleChangeField.TransferAccountId:
                    var oldTr = ch.OldValue is not null && accMap.TryGetValue(ch.OldValue, out var oa) ? oa.Name : "(none)";
                    var newTr = ch.NewValue is not null && accMap.TryGetValue(ch.NewValue, out var na) ? na.Name : "(none)";
                    parts.Add($"Transfer: {oldTr} → {newTr}");
                    break;
                case RuleChangeField.ClearCategory:
                    parts.Add("Clear Category");
                    break;
                case RuleChangeField.ClearTransfer:
                    parts.Add("Clear Transfer");
                    break;
            }
        }

        ChangeSummary = string.Join(", ", parts);
        ChangeBrush = isDelete
            ? new SolidColorBrush(Color.Parse("#E06666"))
            : new SolidColorBrush(Color.Parse("#5CB2F5"));
    }
}

public sealed partial class RulePreviewViewModel : ObservableObject
{
    private readonly FinanceStore _finance;
    private readonly SettingsStore _settings;
    public bool IsTriageSource { get; }

    public ObservableCollection<SelectableRuleViewModel> SelectableRules { get; } = [];
    public ObservableCollection<RuleDiffRowViewModel> DiffRows { get; } = [];
    public ObservableCollection<Account> Accounts { get; } = [];

    [ObservableProperty] private Account? _selectedAccount;
    [ObservableProperty] private int _updateCount;
    [ObservableProperty] private int _deleteCount;
    [ObservableProperty] private string _applyButtonText = "Apply 0 Changes";
    [ObservableProperty] private bool _canApply;

    public RulePreviewResult CurrentPreview { get; private set; } = new([], 0, 0);
    public bool Applied { get; private set; }

    public event Action? RequestClose;

    public RulePreviewViewModel(FinanceStore finance, SettingsStore settings, bool isTriageSource)
    {
        _finance = finance;
        _settings = settings;
        IsTriageSource = isTriageSource;

        foreach (var a in _finance.Accounts) Accounts.Add(a);
        SelectedAccount = _finance.DefaultAccount;

        // Default ALL rules selected (fixes v1 extra click)
        foreach (var r in _finance.Rules.OrderBy(r => r.SortOrder))
        {
            var sr = new SelectableRuleViewModel(r);
            sr.PropertyChanged += (_, _) => RecomputePreview();
            SelectableRules.Add(sr);
        }

        RecomputePreview();
    }

    partial void OnSelectedAccountChanged(Account? value) => UpdateCanApply();

    [RelayCommand]
    private void SelectAllRules()
    {
        foreach (var r in SelectableRules) r.IsSelected = true;
        RecomputePreview();
    }

    [RelayCommand]
    private void SelectNoRules()
    {
        foreach (var r in SelectableRules) r.IsSelected = false;
        RecomputePreview();
    }

    private void RecomputePreview()
    {
        var chosen = SelectableRules.Where(r => r.IsSelected).Select(r => r.Rule).ToList();
        CurrentPreview = IsTriageSource
            ? RulesEngine.PreviewForTriage(chosen, _finance.TriageTransactions)
            : RulesEngine.PreviewForTransactions(chosen, _finance.Transactions);

        UpdateCount = CurrentPreview.UpdateCount;
        DeleteCount = CurrentPreview.DeleteCount;
        int total = CurrentPreview.Items.Count;
        ApplyButtonText = $"Apply {total} Change{(total == 1 ? "" : "s")}";

        var catMap = _finance.Categories.ToDictionary(c => c.Id, StringComparer.Ordinal);
        var accMap = _finance.Accounts.ToDictionary(a => a.Id, StringComparer.Ordinal);
        var currency = _settings.Currency;
        var privacy = _settings.PrivacyMode;

        DiffRows.Clear();
        foreach (var item in CurrentPreview.Items)
        {
            DiffRows.Add(new RuleDiffRowViewModel(item, catMap, accMap, currency, privacy));
        }

        UpdateCanApply();
    }

    private void UpdateCanApply()
    {
        CanApply = CurrentPreview.Items.Count > 0 && (!IsTriageSource || SelectedAccount is not null);
    }

    [RelayCommand]
    private void Apply()
    {
        if (!CanApply) return;
        Applied = true;
        RequestClose?.Invoke();
    }

    [RelayCommand]
    private void Cancel()
    {
        Applied = false;
        RequestClose?.Invoke();
    }
}
