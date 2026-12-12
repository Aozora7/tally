using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tally.App.Services;
using Tally.Core.Models;
using Tally.Core.Stores;

namespace Tally.App.ViewModels;

public sealed class CategoryRowViewModel
{
    public Category Category { get; }
    public int Index { get; }
    public bool CanMoveUp { get; }
    public bool CanMoveDown { get; }

    public string Name => Category.Name;
    public string TypeLabel => Category.Type.ToString();
    public bool ExcludeFromReports => Category.ExcludeFromReports;
    public IBrush TypeBadgeBg { get; }
    public IBrush TypeBadgeFg { get; }

    public CategoryRowViewModel(Category category, int index, int totalCount)
    {
        Category = category;
        Index = index;
        CanMoveUp = index > 0;
        CanMoveDown = index < totalCount - 1;

        (TypeBadgeBg, TypeBadgeFg) = category.Type switch
        {
            CategoryType.Income => (new SolidColorBrush(Color.Parse("#192E22")), new SolidColorBrush(Color.Parse("#52C478"))),
            CategoryType.Fixed => (new SolidColorBrush(Color.Parse("#331B1B")), new SolidColorBrush(Color.Parse("#E06666"))),
            CategoryType.Cyclical => (new SolidColorBrush(Color.Parse("#1A2C3E")), new SolidColorBrush(Color.Parse("#5CB2F5"))),
            _ => (new SolidColorBrush(Color.Parse("#25262B")), new SolidColorBrush(Color.Parse("#A6A7AB")))
        };
    }
}

public sealed partial class CategoriesViewModel : ViewModelBase
{
    private readonly FinanceStore _finance;
    private readonly IDialogService _dialogs;
    private readonly INotificationService _notifications;

    public ObservableCollection<CategoryRowViewModel> Rows { get; } = [];
    public IReadOnlyList<CategoryType> AvailableTypes { get; } =
        [CategoryType.Income, CategoryType.Fixed, CategoryType.Cyclical, CategoryType.Irregular];

    [ObservableProperty] private bool _isEditorOpen;
    [ObservableProperty] private string _editorTitle = "Add Category";
    [ObservableProperty] private string? _editingCategoryId;
    [ObservableProperty] private int _editingSortOrder;
    [ObservableProperty] private string _editorName = string.Empty;
    [ObservableProperty] private CategoryType _editorType = CategoryType.Cyclical;
    [ObservableProperty] private bool _editorExcludeFromReports;
    [ObservableProperty] private string? _editorError;

    public CategoriesViewModel(
        FinanceStore finance,
        IDialogService dialogs,
        INotificationService notifications)
    {
        _finance = finance;
        _dialogs = dialogs;
        _notifications = notifications;

        _finance.Changed += Refresh;
        Refresh();
    }

    public override void OnNavigatedTo() => Refresh();

    private void Refresh()
    {
        Dispatcher.UIThread.Post(() =>
        {
            var ordered = _finance.Categories.OrderBy(c => c.SortOrder).ToList();
            Rows.Clear();
            for (int i = 0; i < ordered.Count; i++)
            {
                Rows.Add(new CategoryRowViewModel(ordered[i], i, ordered.Count));
            }
        });
    }

    [RelayCommand]
    private void MoveUp(CategoryRowViewModel row)
    {
        var ids = Rows.Select(r => r.Category.Id).ToList();
        if (row.Index <= 0 || row.Index >= ids.Count) return;
        (ids[row.Index - 1], ids[row.Index]) = (ids[row.Index], ids[row.Index - 1]);
        _finance.ReorderCategories(ids);
    }

    [RelayCommand]
    private void MoveDown(CategoryRowViewModel row)
    {
        var ids = Rows.Select(r => r.Category.Id).ToList();
        if (row.Index < 0 || row.Index >= ids.Count - 1) return;
        (ids[row.Index], ids[row.Index + 1]) = (ids[row.Index + 1], ids[row.Index]);
        _finance.ReorderCategories(ids);
    }

    [RelayCommand]
    private void OpenAdd()
    {
        EditingCategoryId = null;
        EditorTitle = "Add Category";
        EditorName = string.Empty;
        EditorType = CategoryType.Cyclical;
        EditorExcludeFromReports = false;
        EditorError = null;
        IsEditorOpen = true;
    }

    [RelayCommand]
    private void OpenEdit(CategoryRowViewModel row)
    {
        EditingCategoryId = row.Category.Id;
        EditingSortOrder = row.Category.SortOrder;
        EditorTitle = "Edit Category";
        EditorName = row.Category.Name;
        EditorType = row.Category.Type;
        EditorExcludeFromReports = row.Category.ExcludeFromReports;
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
        if (string.IsNullOrWhiteSpace(EditorName))
        {
            EditorError = "Category name is required.";
            return;
        }

        if (EditingCategoryId is null)
        {
            _finance.AddCategory(EditorName, EditorType, EditorExcludeFromReports);
            _notifications.ShowSuccess("Category Added", $"Created '{EditorName.Trim()}'.");
        }
        else
        {
            _finance.UpdateCategory(new Category
            {
                Id = EditingCategoryId,
                Name = EditorName.Trim(),
                Type = EditorType,
                SortOrder = EditingSortOrder,
                ExcludeFromReports = EditorExcludeFromReports
            });
            _notifications.ShowSuccess("Category Updated", $"Saved changes to '{EditorName.Trim()}'.");
        }

        IsEditorOpen = false;
    }

    [RelayCommand]
    private async Task DeleteAsync(CategoryRowViewModel row)
    {
        int refs = _finance.CountCategoryReferences(row.Category.Id);
        var msg = refs > 0
            ? $"'{row.Name}' is referenced by {refs} transaction(s) or rule(s). Deleting it will leave those references uncategorized. Delete anyway?"
            : $"Delete category '{row.Name}'?";

        if (!await _dialogs.ConfirmAsync("Delete Category", msg, "Delete", isDanger: true))
        {
            return;
        }

        _finance.DeleteCategory(row.Category.Id);
        _notifications.ShowInfo("Category Deleted", $"Removed '{row.Name}'.");
    }
}
