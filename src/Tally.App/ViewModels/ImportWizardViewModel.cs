using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tally.App.Services;
using Tally.Core.Domain;
using Tally.Core.Models;
using Tally.Core.Stores;

namespace Tally.App.ViewModels;

public sealed partial class ColumnMappingItemViewModel : ObservableObject
{
    public int Index { get; }
    public string Header { get; }
    public string SampleText { get; }
    public IReadOnlyList<BankCsvField> Options { get; } =
        [BankCsvField.Date, BankCsvField.Amount, BankCsvField.Description, BankCsvField.Ignore];

    [ObservableProperty] private BankCsvField _selectedField;

    public ColumnMappingItemViewModel(BankCsvColumnInfo info)
    {
        Index = info.Index;
        Header = info.Header;
        SampleText = string.Join(" · ", info.SampleValues);
        SelectedField = info.SuggestedField;
    }
}

public sealed class ImportPreviewRowViewModel
{
    public int RowNumber { get; }
    public string Date { get; }
    public long AmountCents { get; }
    public string AmountDisplay { get; }
    public IBrush AmountBrush { get; }
    public string Description { get; }
    public string Status { get; }
    public IBrush StatusBrush { get; }

    public ImportPreviewRowViewModel(BankCsvMappedRow row, string currency, bool privacyMode)
    {
        RowNumber = row.RowNumber;
        Date = row.Date ?? "—";
        AmountCents = row.AmountCents ?? 0L;
        AmountDisplay = row.AmountCents.HasValue
            ? CurrencyFormatter.FormatCents(row.AmountCents.Value, currency, false, privacyMode)
            : "—";
        AmountBrush = row.AmountCents >= 0
            ? new SolidColorBrush(Color.Parse("#2D8E50"))
            : new SolidColorBrush(Color.Parse("#E05252"));
        Description = row.Description;

        if (!row.IsValid)
        {
            Status = row.Error ?? "Invalid";
            StatusBrush = new SolidColorBrush(Color.Parse("#E05252"));
        }
        else if (row.IsDuplicate)
        {
            Status = "Duplicate";
            StatusBrush = new SolidColorBrush(Color.Parse("#DFA638"));
        }
        else
        {
            Status = "New";
            StatusBrush = new SolidColorBrush(Color.Parse("#52C478"));
        }
    }
}

public sealed partial class ImportWizardViewModel : ViewModelBase
{
    private readonly FinanceStore _finance;
    private readonly SettingsStore _settings;
    private readonly IDialogService _dialogs;
    private readonly INavigationService _navigation;
    private readonly INotificationService _notifications;

    private BankCsvParseResult? _parsed;
    private BankCsvPreviewResult? _preview;

    [ObservableProperty] private int _currentStep = 1; // 1=Upload, 2=Map, 3=Preview, 4=Complete
    [ObservableProperty] private string _fileName = string.Empty;
    [ObservableProperty] private string _detectedInfo = string.Empty;
    [ObservableProperty] private string? _mappingError;
    [ObservableProperty] private int _validNewCount;
    [ObservableProperty] private int _duplicateCount;
    [ObservableProperty] private int _invalidCount;
    [ObservableProperty] private int _importedCount;

    public ObservableCollection<ColumnMappingItemViewModel> Columns { get; } = [];
    public ObservableCollection<ImportPreviewRowViewModel> PreviewRows { get; } = [];

    public bool IsStep1 => CurrentStep == 1;
    public bool IsStep2 => CurrentStep == 2;
    public bool IsStep3 => CurrentStep == 3;
    public bool IsStep4 => CurrentStep == 4;

    partial void OnCurrentStepChanged(int value)
    {
        OnPropertyChanged(nameof(IsStep1));
        OnPropertyChanged(nameof(IsStep2));
        OnPropertyChanged(nameof(IsStep3));
        OnPropertyChanged(nameof(IsStep4));
    }

    public ImportWizardViewModel(
        FinanceStore finance,
        SettingsStore settings,
        IDialogService dialogs,
        INavigationService navigation,
        INotificationService notifications)
    {
        _finance = finance;
        _settings = settings;
        _dialogs = dialogs;
        _navigation = navigation;
        _notifications = notifications;
    }

    [RelayCommand]
    private async Task PickFileAsync()
    {
        var path = await _dialogs.OpenFileAsync("Select Bank CSV / TSV Export",
        [
            new FilePickerFileType("CSV / TSV Files") { Patterns = ["*.csv", "*.tsv", "*.txt"] }
        ]);

        if (!string.IsNullOrWhiteSpace(path))
        {
            await LoadFileAsync(path);
        }
    }

    public async Task LoadFileAsync(string filePath)
    {
        try
        {
            var content = await File.ReadAllTextAsync(filePath);
            _parsed = BankCsvParser.ParseRaw(content);
            if (_parsed.Headers.Count == 0 || _parsed.DataRows.Count == 0)
            {
                _notifications.ShowWarning("Empty CSV", "No transaction rows were found in the selected file.");
                return;
            }

            FileName = Path.GetFileName(filePath);
            var delimLabel = _parsed.Delimiter == "\t" ? "TAB" : $"'{_parsed.Delimiter}'";
            DetectedInfo = $"{FileName} — {_parsed.DataRows.Count} rows, delimiter {delimLabel}, header row #{_parsed.HeaderRowIndex + 1}";

            Columns.Clear();
            foreach (var col in _parsed.Columns)
            {
                Columns.Add(new ColumnMappingItemViewModel(col));
            }

            MappingError = null;
            CurrentStep = 2;
        }
        catch (Exception ex)
        {
            _notifications.ShowError("Failed to Read File", ex.Message);
        }
    }

    [RelayCommand]
    private void GoToPreview()
    {
        if (_parsed is null) return;

        var mapping = Columns.Select(c => c.SelectedField).ToList();
        if (!mapping.Contains(BankCsvField.Date) || !mapping.Contains(BankCsvField.Amount))
        {
            MappingError = "You must map at least one Date column and one Amount column.";
            return;
        }

        MappingError = null;
        _preview = BankCsvParser.MapAndPreview(
            _parsed.DataRows,
            mapping,
            _finance.TriageTransactions,
            _finance.Transactions);

        ValidNewCount = _preview.ValidNewRows.Count;
        DuplicateCount = _preview.DuplicateRows.Count;
        InvalidCount = _preview.InvalidRows.Count;

        var currency = _settings.Currency;
        var privacy = _settings.PrivacyMode;

        PreviewRows.Clear();
        foreach (var r in _preview.ValidNewRows)
            PreviewRows.Add(new ImportPreviewRowViewModel(r, currency, privacy));
        foreach (var r in _preview.DuplicateRows)
            PreviewRows.Add(new ImportPreviewRowViewModel(r, currency, privacy));
        foreach (var r in _preview.InvalidRows)
            PreviewRows.Add(new ImportPreviewRowViewModel(r, currency, privacy));

        CurrentStep = 3;
    }

    [RelayCommand]
    private void CommitImport()
    {
        if (_preview is null || _preview.ValidNewRows.Count == 0) return;

        var toAdd = _preview.ValidNewRows.Select(r => new TriageTransaction
        {
            Id = Guid.NewGuid().ToString(),
            Date = r.Date!,
            Amount = r.AmountCents!.Value,
            Description = r.Description
        }).ToList();

        _finance.AddTriageTransactions(toAdd);
        ImportedCount = toAdd.Count;
        _notifications.ShowSuccess("Import Complete", $"Added {ImportedCount} transaction(s) to Triage.");
        CurrentStep = 4;
    }

    [RelayCommand]
    private void BackToUpload() => CurrentStep = 1;

    [RelayCommand]
    private void BackToMap() => CurrentStep = 2;

    [RelayCommand]
    private void GoToTriage() => _navigation.NavigateTo(NavRoute.Triage);

    [RelayCommand]
    private void ImportAnother()
    {
        _parsed = null;
        _preview = null;
        Columns.Clear();
        PreviewRows.Clear();
        CurrentStep = 1;
    }
}
