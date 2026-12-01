using HouseholdApp.Application.Modules.Expenses.Application.Ports;
using HouseholdApp.Application.Shared.Authorization;
using HouseholdApp.Application.Shared.Identity;
using HouseholdApp.Web.Shared.Localization;
using HouseholdApp.Web.Shared.Web;
using Microsoft.AspNetCore.Mvc;

namespace HouseholdApp.Web.Pages.Expenses;

/// <summary>Uncategorized expenses grouped by description, so one pick labels every expense of a row.</summary>
public class CategorizeExpensesModel(
    ICurrentUser currentUser,
    IHouseholdGuard guard,
    IExpenseQueries expenseQueries,
    IExpenseCommands expenseCommands,
    IExpenseCategories categories) : HouseholdPageModel(currentUser, guard)
{
    [BindProperty(SupportsGet = true)]
    public override Guid HouseholdId { get; set; }

    [BindProperty(SupportsGet = true)]
    public Guid? GroupId { get; set; }

    public IReadOnlyList<UncategorizedRow> Rows { get; private set; } = [];
    public IReadOnlyList<ExpenseCategoryDto> Categories { get; private set; } = [];
    public IReadOnlyList<ExpenseGroupSummary> Groups { get; private set; } = [];

    public async Task OnGetAsync()
    {
        Rows = await expenseQueries.ListUncategorizedAsync(HouseholdId, GroupId);
        Groups = await expenseQueries.ListExpenseGroupsAsync(HouseholdId);
        await LoadCategoriesAsync();
    }

    // Applies to the ids the row showed; an expense categorized meanwhile is simply moved too.
    public async Task<IActionResult> OnPostApplyAsync(List<Guid> expenseIds, Guid? categoryId)
    {
        if (categoryId is null || expenseIds.Count == 0) return Content("");
        try
        {
            await expenseCommands.CategorizeAsync(HouseholdId, expenseIds, categoryId, batchId: Guid.CreateVersion7());
        }
        catch (InvalidOperationException ex)
        {
            Response.Headers["HX-Reswap"] = "beforeend";
            return Content($"<div class=\"field-error\">{System.Net.WebUtility.HtmlEncode(Loc.Explain(ex))}</div>", "text/html");
        }
        // The row disappears; the count above it is refreshed out of band.
        var remaining = await expenseQueries.CountUncategorizedAsync(HouseholdId);
        return Content(
            $"<strong id=\"uncategorized-count\" hx-swap-oob=\"true\">{System.Net.WebUtility.HtmlEncode(Loc["Expenses.Categorize.Remaining", remaining].Value)}</strong>",
            "text/html");
    }

    private async Task LoadCategoriesAsync() =>
        Categories = (await categories.ListAsync(HouseholdId))
            .OrderBy(c => Loc.CategoryName(c), StringComparer.CurrentCultureIgnoreCase).ToList();
}
