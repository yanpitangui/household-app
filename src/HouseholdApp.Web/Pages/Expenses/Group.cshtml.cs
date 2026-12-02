using HouseholdApp.Application.Modules.Expenses.Application.Ports;
using HouseholdApp.Application.Modules.Expenses.Application.Reports;
using HouseholdApp.Application.Modules.Identity.Application.Ports;
using HouseholdApp.Application.Modules.Expenses.Application.Export;
using HouseholdApp.Web.Expenses;
using HouseholdApp.Application.Shared.Authorization;
using HouseholdApp.Application.Shared.Identity;
using HouseholdApp.Web.Shared.Web;
using Microsoft.AspNetCore.Mvc;

namespace HouseholdApp.Web.Pages.Expenses;

public class ExpenseGroupModel(
    ICurrentUser currentUser,
    IHouseholdGuard guard,
    IExpenseQueries expenseQueries,
    IExpenseCommands expenseCommands,
    IGroupSummaries groupSummaries,
    IExpenseCategories categories,
    IUserQuery users,
    IExpenseExport expenseExport) : HouseholdPageModel(currentUser, guard)
{
    [BindProperty(SupportsGet = true)]
    public override Guid HouseholdId { get; set; }

    [BindProperty(SupportsGet = true)]
    public Guid GroupId { get; set; }

    public GroupPage Group { get; private set; } = default!;
    public bool CanManage { get; private set; }
    public string DeleteConfirm { get; private set; } = "";
    public IReadOnlyList<ExpenseTimelineEntry> Entries { get; private set; } = [];
    public UpcomingSummary Upcoming { get; private set; } = UpcomingSummary.Empty;

    public async Task<IActionResult> OnGetAsync()
    {
        // The permission check reads Valtuutus's own store, so it runs alongside the expense reads.
        var canManage = Guard.CanManageAsync(HouseholdId, CurrentUserId);
        var page = await expenseQueries.GetGroupPageAsync(HouseholdId, GroupId, CurrentUserId);
        if (page is null) return NotFound();

        Group = page;
        CanManage = await canManage;
        if (CanManage)
        {
            var counts = page.Schedule;
            var parts = new List<string> { Loc["Confirm.DeleteGroup", page.Name].Value };
            if (counts.ActiveRecurring > 0) parts.Add(Loc["Confirm.DeleteGroup.Recurring", counts.ActiveRecurring].Value);
            if (counts.ActivePlans > 0) parts.Add(Loc["Confirm.DeleteGroup.Plans", counts.ActivePlans].Value);
            DeleteConfirm = string.Join(" ", parts);
        }
        Entries = ExpenseTimeline.Merge(page.Expenses, page.Settlements);
        Upcoming = page.Upcoming;
        return Page();
    }

    // Loaded when the summary is first opened; names are read here because they change without expense events.
    public async Task<IActionResult> OnGetSummaryAsync()
    {
        var summary = await groupSummaries.GetAsync(HouseholdId, GroupId);
        if (summary is null) return NotFound();
        var cats = (await categories.ListAsync(HouseholdId, includeArchived: true)).ToDictionary(c => c.Id);
        var names = (await users.GetByIdsAsync(summary.Members.Select(m => m.UserId)))
            .ToDictionary(u => u.Id, u => u.DisplayName);
        return Partial("_GroupSummary", new GroupSummaryViewModel(summary, cats, names));
    }

    /// <summary>This group as a Splitwise CSV (English), importable back into a group.</summary>
    public async Task<IActionResult> OnGetExportAsync()
    {
        var group = (await expenseExport.GroupsAsync(HouseholdId, GroupId, ExpenseExportFiles.EnglishCategoryNames(Loc))).SingleOrDefault();
        if (group is null) return NotFound();
        return File(ExpenseExportFiles.Bytes(SplitwiseCsvWriter.Write(group)), "text/csv; charset=utf-8",
            SplitwiseCsvWriter.FileName(group.GroupName, new HashSet<string>()));
    }

    public async Task<IActionResult> OnGetOlderAsync(string? cursor)
    {
        var page = await expenseQueries.GetOlderTimelineAsync(HouseholdId, GroupId, cursor);
        var list = new ExpensesListViewModel(
            HouseholdId, GroupId, CurrentUserId, ExpenseTimeline.Merge(page.Expenses, page.Settlements));
        return Partial("_TimelinePage", new TimelinePageViewModel(list, page.NextCursor));
    }

    public async Task<IActionResult> OnPostVoidAsync(Guid expenseId)
    {
        await expenseCommands.VoidExpenseAsync(HouseholdId, expenseId, null);
        TempData["Success"] = Loc["Flash.ExpenseVoided"].Value;
        return RedirectToPage(new { householdId = HouseholdId, groupId = GroupId });
    }

    [RequirePermission(HouseholdPermission.Manage)]
    public async Task<IActionResult> OnPostDeleteAsync()
    {
        // Active groups only: one that is already deleted (or never existed) has nothing left to delete.
        var group = (await expenseQueries.ListExpenseGroupsAsync(HouseholdId)).FirstOrDefault(g => g.Id == GroupId);
        if (group is null) return RedirectToPage("Index", new { householdId = HouseholdId });

        await expenseCommands.DeleteExpenseGroupAsync(HouseholdId, GroupId);
        TempData["Success"] = Loc["Flash.GroupDeletedNamed", group.Name].Value;
        TempData["UndoGroupId"] = GroupId.ToString();
        return RedirectToPage("Index", new { householdId = HouseholdId });
    }
}

public sealed record GroupSummaryViewModel(
    GroupSummary Summary, IReadOnlyDictionary<Guid, ExpenseCategoryDto> Categories, IReadOnlyDictionary<Guid, string> Names);
