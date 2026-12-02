using HouseholdApp.Application.Modules.Expenses.Application.Ports;
using HouseholdApp.Web.Expenses;
using HouseholdApp.Application.Shared.Authorization;
using HouseholdApp.Application.Shared.Identity;
using HouseholdApp.Application.Shared.Time;
using HouseholdApp.Web.Shared.Web;
using Microsoft.AspNetCore.Mvc;

namespace HouseholdApp.Web.Pages.Expenses;

public class ExpensesIndexModel(
    ICurrentUser currentUser,
    IHouseholdGuard guard,
    IExpenseQueries expenseQueries,
    IExpenseCommands expenseCommands,
    IExpenseExport expenseExport,
    IHouseholdClock householdClock)
    : HouseholdPageModel(currentUser, guard)
{
    [BindProperty(SupportsGet = true)]
    public override Guid HouseholdId { get; set; }

    public ExpensesHome Home { get; private set; } = new([], [], [], []);
    public IReadOnlyList<ExpenseTimelineEntry> Entries { get; private set; } = [];
    public UpcomingSummary Upcoming { get; private set; } = UpcomingSummary.Empty;
    public int UncategorizedCount { get; private set; }
    public bool CanManage { get; private set; }

    public async Task OnGetAsync()
    {
        // The permission check reads Valtuutus's own store, so it runs alongside the expense reads.
        var canManage = Guard.CanManageAsync(HouseholdId, CurrentUserId);
        var index = await expenseQueries.GetExpensesIndexAsync(HouseholdId, CurrentUserId);
        Home = index.Home;
        Entries = ExpenseTimeline.Merge(Home.Expenses, Home.Settlements);
        Upcoming = index.Upcoming;
        UncategorizedCount = index.UncategorizedCount;
        CanManage = await canManage;
    }

    /// <summary>Every live group as a Splitwise CSV, plus running recurring expenses and plans, in one zip.</summary>
    public async Task<IActionResult> OnGetExportAsync()
    {
        var groups = await expenseExport.GroupsAsync(HouseholdId, null, ExpenseExportFiles.EnglishCategoryNames(Loc));
        var commitments = await expenseExport.CommitmentsAsync(HouseholdId);
        var today = await householdClock.TodayAsync(HouseholdId);
        return File(ExpenseExportFiles.Zip(groups, commitments), "application/zip",
            $"expenses-{today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)}.zip");
    }

    // Older rows load on demand and do not live-update; the SSE stream keeps rendering Recent only.
    public async Task<IActionResult> OnGetOlderAsync(string? cursor)
    {
        var page = await expenseQueries.GetOlderTimelineAsync(HouseholdId, null, cursor);
        var list = new ExpensesListViewModel(
            HouseholdId, null, CurrentUserId, ExpenseTimeline.Merge(page.Expenses, page.Settlements));
        return Partial("_TimelinePage", new TimelinePageViewModel(list, page.NextCursor));
    }

    public async Task<IActionResult> OnPostVoidAsync(Guid expenseId)
    {
        await expenseCommands.VoidExpenseAsync(HouseholdId, expenseId, null);
        TempData["Success"] = Loc["Flash.ExpenseVoided"].Value;
        return RedirectToPage(new { householdId = HouseholdId });
    }

    // Target of the Undo button in the flash shown after a group is deleted.
    [RequirePermission(HouseholdPermission.Manage)]
    public async Task<IActionResult> OnPostRestoreGroupAsync(Guid groupId)
    {
        try
        {
            await expenseCommands.RestoreExpenseGroupAsync(HouseholdId, groupId);
        }
        catch (InvalidOperationException)
        {
            TempData["Error"] = Loc["Expenses.Group.NotFound"].Value;
            return RedirectToPage(new { householdId = HouseholdId });
        }

        TempData["Success"] = Loc["Flash.GroupRestored"].Value;
        return RedirectToPage(new { householdId = HouseholdId });
    }
}
