using System.Text;
using HouseholdApp.Application.Modules.Expenses.Application.Import;
using HouseholdApp.Application.Modules.Expenses.Application.Ports;
using HouseholdApp.Application.Shared.Authorization;
using HouseholdApp.Application.Shared.Identity;
using HouseholdApp.Web.Shared.Localization;
using HouseholdApp.Web.Shared.Web;
using Microsoft.AspNetCore.Mvc;

namespace HouseholdApp.Web.Pages.Expenses;

/// <summary>One Splitwise category's choice in the mapping table: "none", "new" or a category id.</summary>
public sealed class FillMappingInput
{
    public string Splitwise { get; set; } = "";
    public string Target { get; set; } = "none";
}

/// <summary>
/// Fills in categories of a group imported from Splitwise, from the same CSV. Like the import page, the preview
/// re-renders on every change and Apply posts the whole form natively, so the file is sent again and nothing is kept
/// on the server in between.
/// </summary>
public class ImportCategoriesModel(
    ICurrentUser currentUser,
    IHouseholdGuard guard,
    ICategoryFill categoryFill,
    IExpenseCategories categories,
    IExpenseQueries expenseQueries) : HouseholdPageModel(currentUser, guard)
{
    private const long MaxFileBytes = 1024 * 1024;

    [BindProperty(SupportsGet = true)]
    public override Guid HouseholdId { get; set; }

    [BindProperty]
    public IFormFile? Upload { get; set; }

    [BindProperty]
    public Guid? GroupId { get; set; }

    [BindProperty]
    public List<FillMappingInput> Mapping { get; set; } = [];

    /// <summary>Set after a fill, so the page can offer to undo it.</summary>
    [BindProperty(SupportsGet = true)]
    public Guid? Batch { get; set; }

    public IReadOnlyList<ExpenseGroupSummary> Groups { get; private set; } = [];
    public IReadOnlyList<ExpenseCategoryDto> Categories { get; private set; } = [];
    public CategoryFillPreview? Preview { get; private set; }

    [RequirePermission(HouseholdPermission.Manage)]
    public async Task OnGetAsync() => await LoadLookupsAsync();

    [RequirePermission(HouseholdPermission.Manage)]
    public async Task<IActionResult> OnPostPreviewAsync()
    {
        await LoadLookupsAsync();
        Preview = await BuildPreviewAsync();
        return Partial("_ImportCategoriesPreview", this);
    }

    [RequirePermission(HouseholdPermission.Manage)]
    public async Task<IActionResult> OnPostApplyAsync()
    {
        await LoadLookupsAsync();
        var csv = await ReadUploadAsync();
        if (GroupId is not { } groupId || csv is null)
        {
            Preview = await BuildPreviewAsync();
            return Page();
        }

        var mapping = Mapping
            .Where(m => m.Splitwise.Length > 0)
            .GroupBy(m => m.Splitwise).Select(g => g.Last())
            .ToDictionary(m => m.Splitwise, m => ToTarget(m));
        try
        {
            var result = await categoryFill.ApplyAsync(HouseholdId, groupId, csv, mapping);
            TempData["Success"] = Loc["Flash.CategoryFillDone", result.Categorized].Value;
            return RedirectToPage(new { householdId = HouseholdId, batch = result.BatchId });
        }
        catch (InvalidOperationException ex)
        {
            ModelState.AddModelError("", Loc.Explain(ex));
            Preview = await BuildPreviewAsync();
            return Page();
        }
    }

    [RequirePermission(HouseholdPermission.Manage)]
    public async Task<IActionResult> OnPostUndoAsync(Guid batchId)
    {
        var cleared = await categoryFill.UndoAsync(HouseholdId, batchId);
        TempData["Success"] = Loc["Flash.CategoryFillUndone", cleared].Value;
        return RedirectToPage(new { householdId = HouseholdId });
    }

    /// <summary>The value the mapping select starts on: what was posted, else the suggested default.</summary>
    public string SelectedTarget(FillCategoryRow row) =>
        Mapping.FirstOrDefault(m => m.Splitwise == row.SplitwiseCategory)?.Target
        ?? row.Default switch
        {
            CategoryTarget.Existing e => e.CategoryId.ToString(),
            CategoryTarget.Create => "new",
            _ => "none"
        };

    private static CategoryTarget ToTarget(FillMappingInput m) =>
        m.Target == "new" ? new CategoryTarget.Create(m.Splitwise)
        : Guid.TryParse(m.Target, out var id) ? new CategoryTarget.Existing(id)
        : new CategoryTarget.None();

    private async Task<CategoryFillPreview?> BuildPreviewAsync()
    {
        if (GroupId is not { } groupId) return null;
        if (Upload is null || Upload.Length == 0)
            return new CategoryFillPreview(null, [], [new ImportError(ImportErrorCode.NoFile)]);
        if (Upload.Length > MaxFileBytes)
            return new CategoryFillPreview(null, [], [new ImportError(ImportErrorCode.FileTooLarge)]);
        var csv = await ReadUploadAsync();
        try
        {
            return await categoryFill.PreviewAsync(HouseholdId, groupId, csv!);
        }
        catch (InvalidOperationException ex)
        {
            ModelState.AddModelError("", Loc.Explain(ex));
            return null;
        }
    }

    private async Task<string?> ReadUploadAsync()
    {
        if (Upload is null || Upload.Length == 0 || Upload.Length > MaxFileBytes) return null;
        using var reader = new StreamReader(Upload.OpenReadStream(), Encoding.UTF8);
        return await reader.ReadToEndAsync();
    }

    private async Task LoadLookupsAsync()
    {
        Groups = await expenseQueries.ListExpenseGroupsAsync(HouseholdId);
        Categories = (await categories.ListAsync(HouseholdId))
            .OrderBy(c => Loc.CategoryName(c), StringComparer.CurrentCultureIgnoreCase).ToList();
    }
}
