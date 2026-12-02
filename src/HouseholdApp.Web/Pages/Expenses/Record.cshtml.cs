using HouseholdApp.Web.Shared.Localization;
using System.ComponentModel.DataAnnotations;
using HouseholdApp.Application.Modules.Expenses.Application.Ports;
using HouseholdApp.Application.Modules.Expenses.Domain;
using HouseholdApp.Application.Shared.Domain;
using HouseholdApp.Application.Modules.Households.Application.Ports;
using HouseholdApp.Application.Shared.Authorization;
using HouseholdApp.Application.Shared.Identity;
using HouseholdApp.Application.Shared.Time;
using HouseholdApp.Web.Shared.Web;
using Marten.Exceptions;
using Microsoft.AspNetCore.Mvc;

namespace HouseholdApp.Web.Pages.Expenses;

public class RecordExpenseModel(
    ICurrentUser currentUser,
    IHouseholdGuard guard,
    IExpenseCommands expenseCommands,
    IExpenseQueries expenseQueries,
    IInstallmentPlanCommands planCommands,
    IRecurringExpenseCommands recurringCommands,
    IHouseholdQueries householdQueries,
    IExpenseCategories expenseCategories,
    IDescriptionSuggestions descriptionSuggestions,
    IHouseholdClock householdClock,
    TimeProvider timeProvider) : HouseholdPageModel(currentUser, guard)
{
    [BindProperty(SupportsGet = true)]
    public override Guid HouseholdId { get; set; }

    [BindProperty(SupportsGet = true)]
    public Guid? ExpenseId { get; set; }

    [BindProperty, Required]
    public string Description { get; set; } = "";

    [BindProperty]
    public DateOnly Date { get; set; }

    [BindProperty, Range(0.01, double.MaxValue)]
    public decimal Amount { get; set; }

    [BindProperty]
    public Guid GroupId { get; set; }

    [BindProperty]
    public Guid? CategoryId { get; set; }

    public IReadOnlyList<ExpenseCategoryDto> Categories { get; private set; } = [];

    [BindProperty]
    public Guid PayerId { get; set; }

    [BindProperty]
    public List<Guid> SplitMemberIds { get; set; } = [];

    [BindProperty]
    public List<Guid> AllocationUserIds { get; set; } = [];

    [BindProperty]
    public List<long> AllocationCents { get; set; } = [];

    [BindProperty(SupportsGet = true)]
    public string Repeat { get; set; } = "once";

    [BindProperty(SupportsGet = true)]
    public Guid? RecurringId { get; set; }

    [BindProperty]
    public RecurrenceFrequency RecurringFrequency { get; set; } = RecurrenceFrequency.Monthly;

    [BindProperty]
    public DateOnly? RecurringFirstDate { get; set; }

    [BindProperty]
    public TimeOnly RecurringTime { get; set; } = new(12, 0);

    [BindProperty]
    public bool RecurringCatchUp { get; set; }

    public int RecurringCatchUpCount { get; private set; }

    [BindProperty]
    public int InstallmentCount { get; set; } = 2;

    [BindProperty]
    public bool AmountIsPerInstallment { get; set; }

    [BindProperty]
    public DateOnly? FirstInstallmentDate { get; set; }

    /// <summary>Optional down payment (installment number 0) paid on the purchase date, in currency units.</summary>
    [BindProperty, Range(0, double.MaxValue)]
    public decimal DownPayment { get; set; }

    [BindProperty(SupportsGet = true)]
    public Guid? PlanId { get; set; }

    public InstallmentPlanPage? EditingPlan { get; private set; }

    public RecurringExpensePage? EditingRecurringExpense { get; private set; }

    /// <summary>The remaining amount split in proportion to the plan's per-installment split, seeding the split panel.</summary>
    public IReadOnlyList<Allocation> EditingPlanAllocations { get; private set; } = [];

    public IReadOnlyList<ExpenseGroupSummary> Groups { get; private set; } = [];
    public IReadOnlyList<HouseholdMemberDto> Members { get; private set; } = [];
    public ExpenseDetail? Editing { get; private set; }

    public async Task<IActionResult> OnGetAsync(Guid? group)
    {
        Date = await householdClock.TodayAsync(HouseholdId);
        PayerId = CurrentUserId;
        if (group is { } presetGroupId) GroupId = presetGroupId;

        if (ExpenseId.HasValue)
        {
            var existing = await expenseQueries.GetExpenseAsync(ExpenseId.Value);
            if (existing is null || existing.IsVoided || existing.HouseholdId != HouseholdId)
            {
                TempData["Error"] = Loc["Expenses.CannotEditVoided"].Value;
                return RedirectToPage("Index", new { householdId = HouseholdId });
            }

            Editing = existing;
            Description = existing.Description;
            Date = DateOnly.FromDateTime(existing.Date.Date);
            Amount = existing.TotalCents / 100m;
            GroupId = existing.ExpenseGroupId;
            CategoryId = existing.CategoryId;
            PayerId = existing.FundingSources.Count > 0 ? existing.FundingSources[0].UserId : CurrentUserId;
        }

        if (PlanId.HasValue)
        {
            if (await LoadEditablePlanAsync() is { } ended) return ended;
            Description = EditingPlan!.Summary.Description;
            GroupId = EditingPlan.ExpenseGroupId;
            CategoryId = EditingPlan.CategoryId;
            PayerId = EditingPlan.PayerId;
        }

        if (RecurringId.HasValue)
        {
            if (await LoadEditableRecurringExpenseAsync() is { } ended) return ended;
            var recurring = EditingRecurringExpense!;
            Description = recurring.Description;
            Amount = recurring.TotalCents / 100m;
            GroupId = recurring.ExpenseGroupId;
            CategoryId = recurring.CategoryId;
            PayerId = recurring.PayerId;
            RecurringFrequency = recurring.Schedule.Frequency;
            RecurringFirstDate = recurring.Schedule.FirstDate;
            RecurringTime = recurring.Schedule.Time;
            Repeat = "recurring";
            AllocationUserIds = recurring.Split.Select(s => s.UserId).ToList();
            AllocationCents = recurring.Split.Select(s => s.Cents).ToList();
        }

        if (Repeat == "recurring" && RecurringFirstDate is null) RecurringFirstDate = Date;
        await UpdateRecurringCatchUpCountAsync();

        await LoadLookups();
        if (GroupId == Guid.Empty && Groups.Count == 1) GroupId = Groups[0].Id;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        // A cleared or absent date falls back to household today, so a re-render shows a real date.
        if (Date == default) Date = await householdClock.TodayAsync(HouseholdId);
        if (RecurringId.HasValue && await LoadEditableRecurringExpenseAsync() is { } ended) return ended;
        if (PlanId.HasValue && await LoadEditablePlanAsync() is { } endedPlan) return endedPlan;
        await UpdateRecurringCatchUpCountAsync();

        // An unpicked group posts an empty value; the picker shows a prompt for it in place of the binding error.
        if (ModelState[nameof(GroupId)] is { AttemptedValue: "" } groupEntry)
        {
            groupEntry.Errors.Clear();
            groupEntry.Errors.Add(Loc["Expenses.Error.SelectGroup"].Value);
        }

        if (!ModelState.IsValid)
        {
            await LoadLookups();
            return Page();
        }

        var cents = (long)(Amount * 100);
        var funding = new[] { new FundingSourceDto(PayerId, cents) };

        List<AllocationDto> allocations;

        if (AllocationUserIds.Count > 0 && AllocationUserIds.Count == AllocationCents.Count)
        {
            var sum = AllocationCents.Sum();
            if (sum != cents)
            {
                ModelState.AddModelError("", Loc["Expenses.Error.AllocationSum"].Value);
                await LoadLookups();
                return Page();
            }
            allocations = AllocationUserIds
                .Zip(AllocationCents, (id, c) => new AllocationDto(id, c))
                .ToList();
        }
        else
        {
            if (SplitMemberIds.Count == 0)
            {
                ModelState.AddModelError("SplitMemberIds", Loc["Expenses.Error.SelectMember"].Value);
                await LoadLookups();
                return Page();
            }
            var share = cents / SplitMemberIds.Count;
            var remainder = cents % SplitMemberIds.Count;
            allocations = SplitMemberIds
                .Select((id, i) => new AllocationDto(id, share + (i == 0 ? remainder : 0)))
                .ToList();
        }

        var date = new DateTimeOffset(Date, TimeOnly.MinValue, TimeSpan.Zero);

        if (RecurringId is { } editRecurringId)
        {
            var recurring = EditingRecurringExpense!;
            var schedule = new RecurrenceSchedule(RecurringFrequency, RecurringFirstDate ?? recurring.Schedule.FirstDate, RecurringTime);
            try
            {
                await recurringCommands.UpdateAsync(
                    HouseholdId, editRecurringId, Description, schedule, funding, allocations, CategoryId);
            }
            catch (InvalidOperationException ex)
            {
                await LoadLookups();
                ModelState.AddModelError("", Loc.Explain(ex));
                return Page();
            }
            catch (StreamLockedException)
            {
                TempData["Error"] = Loc["Expenses.Recurring.Busy"].Value;
                return RedirectToPage("RecurringDetail", new { householdId = HouseholdId, recurringId = editRecurringId });
            }

            TempData["Success"] = Loc["Flash.RecurringUpdated"].Value;
            return RedirectToPage("RecurringDetail", new { householdId = HouseholdId, recurringId = editRecurringId });
        }

        if (Repeat == "recurring" && !ExpenseId.HasValue && !PlanId.HasValue)
        {
            await LoadLookups();
            if (GroupMissing()) return Page();

            var schedule = new RecurrenceSchedule(RecurringFrequency, RecurringFirstDate ?? Date, RecurringTime);
            try
            {
                var recurringId = await recurringCommands.CreateAsync(
                    HouseholdId, GroupId, Description, schedule, funding, allocations, RecurringCatchUp, CategoryId);
                TempData["Success"] = Loc["Flash.RecurringCreated"].Value;
                return RedirectToPage("RecurringDetail", new { householdId = HouseholdId, recurringId });
            }
            catch (InvalidOperationException ex)
            {
                ModelState.AddModelError("", Loc.Explain(ex));
                return Page();
            }
            catch (StreamLockedException)
            {
                TempData["Error"] = Loc["Expenses.Recurring.Busy"].Value;
                return RedirectToPage("Recurring", new { householdId = HouseholdId });
            }
        }

        if (PlanId is { } editPlanId)
        {
            try
            {
                await planCommands.UpdateAsync(HouseholdId, editPlanId, Description, PayerId, allocations, CategoryId);
            }
            catch (InvalidOperationException ex)
            {
                await LoadLookups();
                ModelState.AddModelError("", Loc.Explain(ex));
                return Page();
            }
            catch (StreamLockedException)
            {
                TempData["Error"] = Loc["Expenses.Plan.Busy"].Value;
                return RedirectToPage("Plan", new { householdId = HouseholdId, planId = editPlanId });
            }

            TempData["Success"] = Loc["Flash.PlanUpdated"].Value;
            return RedirectToPage("Plan", new { householdId = HouseholdId, planId = editPlanId });
        }

        if (Repeat == "installments" && !ExpenseId.HasValue)
        {
            await LoadLookups();
            if (GroupMissing()) return Page();

            // Total mode: the form amount is the plan total. Per-installment mode: the form holds one installment,
            // so the total is amount x count plus the down payment.
            var downCents = (long)Math.Round(DownPayment * 100, MidpointRounding.AwayFromZero);
            var totalCents = AmountIsPerInstallment ? cents * InstallmentCount + downCents : cents;
            var planAllocations = downCents > 0
                ? InstallmentSchedule
                    .Distribute(totalCents, allocations.Select(a => new Allocation(a.UserId, a.Cents)).ToList())
                    .Select(a => new AllocationDto(a.UserId, a.Cents))
                    .ToList()
                : allocations.Select(a => a with { Cents = a.Cents * (AmountIsPerInstallment ? InstallmentCount : 1) }).ToList();
            try
            {
                var planId = await planCommands.CreateAsync(
                    HouseholdId, GroupId, Description, PayerId, totalCents, downCents, InstallmentCount,
                    Date, FirstInstallmentDate ?? Date, planAllocations, CategoryId);
                TempData["Success"] = Loc["Flash.PlanCreated"].Value;
                return RedirectToPage("Plan", new { householdId = HouseholdId, planId });
            }
            catch (InvalidOperationException ex)
            {
                ModelState.AddModelError("", Loc.Explain(ex));
                return Page();
            }
        }

        if (ExpenseId.HasValue)
        {
            var existing = await expenseQueries.GetExpenseAsync(ExpenseId.Value);
            if (existing is null || existing.IsVoided || existing.HouseholdId != HouseholdId)
            {
                TempData["Error"] = Loc["Expenses.CannotEditVoided"].Value;
                return RedirectToPage("Index", new { householdId = HouseholdId });
            }

            try
            {
                await expenseCommands.EditExpenseAsync(
                    HouseholdId, ExpenseId.Value, Description, date, funding, allocations, CategoryId);
            }
            catch (DomainRuleException ex)
            {
                await LoadLookups();
                ModelState.AddModelError("", Loc.Explain(ex));
                return Page();
            }
            TempData["Success"] = Loc["Flash.ExpenseUpdated"].Value;
            return RedirectToPage("Group", new { householdId = HouseholdId, groupId = existing.ExpenseGroupId });
        }

        await LoadLookups();
        if (GroupMissing()) return Page();

        try
        {
            await expenseCommands.RecordExpenseAsync(HouseholdId, GroupId, Description, date, funding, allocations, CategoryId);
        }
        catch (DomainRuleException ex)
        {
            ModelState.AddModelError("", Loc.Explain(ex));
            return Page();
        }
        TempData["Success"] = Loc["Flash.ExpenseRecorded"].Value;
        return RedirectToPage("Group", new { householdId = HouseholdId, groupId = GroupId });
    }

    private void SetEditingPlan(InstallmentPlanPage plan)
    {
        EditingPlan = plan;
        EditingPlanAllocations = InstallmentSchedule.Distribute(
            plan.Summary.RemainingCents,
            plan.SplitPerInstallment.Select(s => new Allocation(s.UserId, s.Cents)).ToList());
    }

    private async Task<IActionResult?> LoadEditableRecurringExpenseAsync()
    {
        var recurringId = RecurringId!.Value;
        var recurring = await expenseQueries.GetRecurringExpensePageAsync(HouseholdId, recurringId, CurrentUserId);
        if (recurring is null)
        {
            TempData["Error"] = Loc["Expenses.Recurring.NotFound"].Value;
            return RedirectToPage("Recurring", new { householdId = HouseholdId });
        }

        if (recurring.Status == RecurringExpenseStatus.Ended)
        {
            TempData["Error"] = Loc["Expenses.Recurring.AlreadyEnded"].Value;
            return RedirectToPage("RecurringDetail", new { householdId = HouseholdId, recurringId });
        }

        EditingRecurringExpense = recurring;
        return null;
    }

    private async Task UpdateRecurringCatchUpCountAsync()
    {
        if (!RecurringId.HasValue && RecurringFirstDate is { } firstDate)
        {
            var now = timeProvider.GetUtcNow();
            var zone = await householdClock.ZoneAsync(HouseholdId);
            var schedule = new RecurrenceSchedule(RecurringFrequency, firstDate, RecurringTime);
            RecurringCatchUpCount = firstDate < HouseholdTime.Today(zone, now)
                ? schedule.In(zone).CountThrough(now)
                : 0;
        }
    }

    /// <summary>
    /// Loads the plan being edited and pins Amount to what is still remaining, so a re-render after a failed POST
    /// never carries a stale amount. Returns a redirect when the plan can no longer be edited.
    /// </summary>
    private async Task<IActionResult?> LoadEditablePlanAsync()
    {
        var planId = PlanId!.Value;
        var plan = await expenseQueries.GetInstallmentPlanPageAsync(HouseholdId, planId, CurrentUserId);
        if (plan is null)
        {
            TempData["Error"] = Loc["Expenses.Plan.NotFound"].Value;
            return RedirectToPage("Index", new { householdId = HouseholdId });
        }

        if (plan.Summary.Status != InstallmentPlanStatus.Active || plan.Summary.RemainingCents == 0)
        {
            TempData["Error"] = Loc["Expenses.Plan.Ended"].Value;
            return RedirectToPage("Plan", new { householdId = HouseholdId, planId });
        }

        SetEditingPlan(plan);
        Amount = plan.Summary.RemainingCents / 100m;
        return null;
    }

    // An unpicked group gets its own message beside the picker; a picked group that no longer lists was deleted meanwhile.
    private bool GroupMissing()
    {
        if (GroupId == Guid.Empty)
        {
            ModelState.AddModelError(nameof(GroupId), Loc["Expenses.Error.SelectGroup"].Value);
            return true;
        }
        if (Groups.Any(g => g.Id == GroupId)) return false;
        ModelState.AddModelError("", Loc["Expenses.Group.Gone"].Value);
        return true;
    }

    private async Task LoadLookups()
    {
        var groupsTask = expenseQueries.ListExpenseGroupsAsync(HouseholdId);
        var membersTask = householdQueries.GetMembersAsync(HouseholdId);
        await Task.WhenAll(groupsTask, membersTask);
        Groups = groupsTask.Result;
        Members = membersTask.Result;
        // An archived category stays offered only on the expense or template that already has it.
        Categories = (await expenseCategories.ListAsync(HouseholdId, includeArchived: true))
            .Where(c => !c.IsArchived || c.Id == CategoryId)
            .OrderBy(c => Loc.CategoryName(c), StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>The category last used for this description, for the form to preselect while the picker is untouched.</summary>
    public async Task<IActionResult> OnGetSuggestCategoryAsync(string? description) =>
        new JsonResult(new
        {
            categoryId = string.IsNullOrWhiteSpace(description)
                ? null
                : await descriptionSuggestions.SuggestCategoryAsync(HouseholdId, description)
        });

    public async Task<IActionResult> OnGetSuggestDescriptionsAsync(string? description) =>
        new JsonResult(await descriptionSuggestions.SuggestAsync(HouseholdId, description, limit: 6));
}
