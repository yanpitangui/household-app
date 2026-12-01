using HouseholdApp.Application.Modules.Expenses.Application.Ports;
using HouseholdApp.Application.Shared.Authorization;
using HouseholdApp.Application.Shared.Identity;
using HouseholdApp.Web.Shared.Localization;
using HouseholdApp.Web.Shared.Web;
using Microsoft.AspNetCore.Mvc;

namespace HouseholdApp.Web.Pages.Expenses;

public class ExpenseCategoriesModel(
    ICurrentUser currentUser,
    IHouseholdGuard guard,
    IExpenseCategories categories) : HouseholdPageModel(currentUser, guard)
{
    [BindProperty(SupportsGet = true)]
    public override Guid HouseholdId { get; set; }

    public IReadOnlyList<ExpenseCategoryDto> Active { get; private set; } = [];
    public IReadOnlyList<ExpenseCategoryDto> Archived { get; private set; } = [];

    [RequirePermission(HouseholdPermission.Manage)]
    public async Task OnGetAsync() => await LoadAsync();

    [RequirePermission(HouseholdPermission.Manage)]
    public Task<IActionResult> OnPostCreateAsync(string? name, string? icon) =>
        RunAsync(() => categories.CreateAsync(HouseholdId, name ?? "", icon ?? ""), "Flash.CategoryCreated");

    // A default left with an empty name keeps following the viewer's language.
    [RequirePermission(HouseholdPermission.Manage)]
    public Task<IActionResult> OnPostUpdateAsync(Guid categoryId, string? name, string? icon) =>
        RunAsync(() => categories.UpdateAsync(
            HouseholdId, categoryId, string.IsNullOrWhiteSpace(name) ? null : name, icon ?? ""), "Flash.CategoryUpdated");

    [RequirePermission(HouseholdPermission.Manage)]
    public Task<IActionResult> OnPostArchiveAsync(Guid categoryId) =>
        RunAsync(() => categories.ArchiveAsync(HouseholdId, categoryId), "Flash.CategoryArchived");

    [RequirePermission(HouseholdPermission.Manage)]
    public Task<IActionResult> OnPostRestoreAsync(Guid categoryId) =>
        RunAsync(() => categories.RestoreAsync(HouseholdId, categoryId), "Flash.CategoryRestored");

    private async Task<IActionResult> RunAsync(Func<Task> action, string successKey)
    {
        try
        {
            await action();
        }
        catch (InvalidOperationException ex)
        {
            TempData["Error"] = Loc.Explain(ex);
            return RedirectToPage(new { householdId = HouseholdId });
        }
        TempData["Success"] = Loc[successKey].Value;
        return RedirectToPage(new { householdId = HouseholdId });
    }

    private async Task LoadAsync()
    {
        var all = (await categories.ListAsync(HouseholdId, includeArchived: true))
            .OrderBy(c => Loc.CategoryName(c), StringComparer.CurrentCultureIgnoreCase).ToList();
        Active = all.Where(c => !c.IsArchived).ToList();
        Archived = all.Where(c => c.IsArchived).ToList();
    }
}
