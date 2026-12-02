using HouseholdApp.Application.Modules.Expenses.Application.Ports;
using HouseholdApp.Application.Modules.Expenses.Application.Reports;
using HouseholdApp.Application.Modules.Expenses.Domain;
using HouseholdApp.Application.Modules.Expenses.Infrastructure.CompiledQueries;
using HouseholdApp.Application.Modules.Expenses.Infrastructure.Projections;
using HouseholdApp.Application.Modules.Identity.Application.Ports;
using HouseholdApp.Application.Shared.Domain;
using HouseholdApp.Application.Shared.Time;
using Marten;

namespace HouseholdApp.Application.Modules.Expenses.Application.Operations;

/// <summary>
/// Reports over Expenses (never Settlements): voided expenses and deleted groups never count, and an expense counts in
/// the period of its own date, so installments land in the month they fall due.
/// </summary>
public sealed class ExpenseReportService(
    IQuerySession querySession,
    IUserQuery userQuery,
    IHouseholdClock householdClock,
    TimeProvider time) : IExpenseReports
{
    private const int MonthsAhead = 12;

    public async Task<ExpenseReport> GetReportAsync(
        Guid householdId, Guid viewerId, ReportPeriod period, ReportPerspective perspective, CancellationToken ct = default)
    {
        var groups = await ActiveGroupsAsync(householdId, ct);
        var (from, to) = ReportBuilder.Window(period);
        var rows = await LoadRowsAsync(householdId, groups, from, to, ct);
        var today = await householdClock.TodayAsync(householdId, ct);
        var totals = ReportBuilder.Build(rows, period, perspective, viewerId, today);

        var categories = await LoadCategoriesAsync(householdId, ct);
        var profiles = (await userQuery.GetByIdsAsync(totals.Members.Select(m => m.UserId), ct)).ToDictionary(p => p.Id);

        return new ExpenseReport(
            totals,
            totals.ByCategory.Select(s => new CategorySlice(
                s.Id is { } id ? categories.GetValueOrDefault(id) : null, s.Cents, s.Count)).ToList(),
            totals.ByGroup.Select(s => new GroupSlice(
                s.Id!.Value, groups[s.Id.Value].Name, GroupIcons.Display(groups[s.Id.Value].Icon), s.Cents, s.Count)).ToList(),
            totals.Members.Select(m => new MemberSpendRow(
                m.UserId, profiles.GetValueOrDefault(m.UserId)?.DisplayName ?? "?", m.PaidCents, m.ShareCents)).ToList());
    }

    public async Task<IReadOnlyList<ReportExpense>> ListExpensesAsync(
        Guid householdId, Guid viewerId, ReportPeriod period, ReportPerspective perspective, ReportFilter filter,
        CancellationToken ct = default)
    {
        var groups = await ActiveGroupsAsync(householdId, ct);
        var rows = await LoadRowsAsync(householdId, groups, period.Start, period.End, ct);
        var categories = await LoadCategoriesAsync(householdId, ct);

        bool Matches(ReportRow r) =>
            (filter.GroupId is null || r.GroupId == filter.GroupId)
            && (!filter.Uncategorized || r.CategoryId is null)
            && (filter.CategoryId is null || r.CategoryId == filter.CategoryId)
            && (filter.Kind is null || r.Kind == filter.Kind);

        return rows
            .Where(Matches)
            .Select(r => (Row: r, Cents: ReportBuilder.Amount(r, perspective, viewerId)))
            .Where(x => x.Cents > 0)
            .OrderByDescending(x => x.Cents).ThenByDescending(x => x.Row.Date)
            .Select(x => new ReportExpense(
                x.Row.Id, x.Row.Description, x.Row.Date, x.Cents, x.Row.TotalCents,
                groups[x.Row.GroupId].Name, GroupIcons.Display(groups[x.Row.GroupId].Icon),
                x.Row.CategoryId is { } c ? categories.GetValueOrDefault(c) : null))
            .ToList();
    }

    public async Task<InsightsReport> GetInsightsAsync(
        Guid householdId, Guid viewerId, ReportPeriod period, ReportPerspective perspective, CancellationToken ct = default)
    {
        var groups = await ActiveGroupsAsync(householdId, ct);
        var today = await householdClock.TodayAsync(householdId, ct);
        // The balance chart starts from the viewer's net before its first month; everything else reads the trend window.
        var (from, _) = ReportBuilder.Window(period);
        var since = DateOnly.FromDayNumber(Math.Min(from.DayNumber, MoreInsights.BalanceStart(period).DayNumber));
        var sinceRows = await LoadRowsAsync(householdId, groups, since, period.End, ct);
        var opening = await ReportQueries.ViewerNetBeforeAsync(querySession, householdId, groups.Keys, since, viewerId, ct);
        var rows = sinceRows.Where(r => r.Date >= from).ToList();
        var counted = rows.Select(r => (Row: r, Cents: ReportBuilder.Amount(r, perspective, viewerId))).Where(x => x.Cents > 0).ToList();
        var inPeriod = counted.Where(x => period.Contains(x.Row.Date)).ToList();

        var settlements = await ReportQueries.SettlementsAsync(querySession, householdId, groups, ct);

        // Only the month in progress gets a forecast, so only it reads what plans and templates will create.
        IReadOnlyList<CommittedItem>? committed = null;
        if (period.Granularity == ReportGranularity.Month && period.Contains(today))
        {
            var sources = await LoadCommitmentSourcesAsync(householdId, groups, ct);
            committed = await ProjectAsync(householdId, sources, viewerId, today, period.End, ct);
        }

        var flows = MoreInsights.Flows(rows, period);
        var fronting = FrontingBuilder.Build(sinceRows, settlements, period, viewerId, today, since);
        var memberIds = flows.Select(f => f.PayerId).Concat(fronting.Select(f => f.OtherId))
            .Concat(settlements.SelectMany(s => new[] { s.PayerId, s.RecipientId })).Append(viewerId).Distinct();
        var names = (await userQuery.GetByIdsAsync(memberIds, ct)).ToDictionary(p => p.Id, p => p.DisplayName);

        return new InsightsReport(
            InsightsBuilder.Build(rows, period, perspective, viewerId, today, committed),
            await LoadCategoriesAsync(householdId, ct),
            MoreInsights.Ytd(counted, period, today),
            MoreInsights.PriceTrends(counted, period),
            await RecurringChangesAsync(householdId, groups, period, ct),
            MoreInsights.Tree(inPeriod, "…"),
            flows,
            MoreInsights.Balance(sinceRows, opening, settlements, period, viewerId),
            MoreInsights.Settlements(settlements, period, viewerId),
            names,
            fronting);
    }

    // Template edits in the 12 months up to the period end that changed the amount, newest first.
    private async Task<IReadOnlyList<RecurringPriceChange>> RecurringChangesAsync(
        Guid householdId, Dictionary<Guid, ExpenseGroupDocument> groups, ReportPeriod period, CancellationToken ct)
    {
        var from = new DateTimeOffset(period.End.AddMonths(-MoreInsights.MonthsShown), TimeOnly.MinValue, TimeSpan.Zero);
        var to = new DateTimeOffset(period.End, TimeOnly.MinValue, TimeSpan.Zero);
        var updates = await querySession.Events.QueryRawEventDataOnly<RecurringExpenseUpdated>()
            .Where(e => e.HouseholdId == householdId && e.OccurredAt >= from && e.OccurredAt < to)
            .ToListAsync(ct);
        return updates
            .Where(e => groups.ContainsKey(e.ExpenseGroupId))
            .Select(e => new RecurringPriceChange(
                e.RecurringExpenseId, e.Description, DateOnly.FromDateTime(e.OccurredAt.UtcDateTime),
                e.PreviousAmountCents, e.FundingSources.Sum(f => f.Cents)))
            .Where(c => c.OldCents != c.NewCents && c.OldCents > 0)
            .OrderByDescending(c => c.Date)
            .ToList();
    }

    public async Task<IReadOnlyList<ExportRow>> ExportAsync(
        Guid householdId, Guid viewerId, ReportPeriod period, CancellationToken ct = default)
    {
        var groups = await ActiveGroupsAsync(householdId, ct);
        var rows = await LoadRowsAsync(householdId, groups, period.Start, period.End, ct);
        var categories = await LoadCategoriesAsync(householdId, ct);
        var profiles = (await userQuery.GetByIdsAsync(rows.SelectMany(r => r.FundingSources.Select(f => f.UserId)).Distinct(), ct))
            .ToDictionary(p => p.Id);
        return rows.OrderBy(r => r.Date).ThenBy(r => r.Description)
            .Select(r => new ExportRow(
                r.Date, r.Description, r.CategoryId is { } c ? categories.GetValueOrDefault(c) : null,
                groups[r.GroupId].Name, r.Kind, r.TotalCents,
                r.Allocations.Where(a => a.UserId == viewerId).Sum(a => a.Cents),
                string.Join(" + ", r.FundingSources.Select(f => profiles.GetValueOrDefault(f.UserId)?.DisplayName ?? "?"))))
            .ToList();
    }

    public async Task<CommitmentsReport> GetCommitmentsAsync(
        Guid householdId, Guid viewerId, ReportPerspective perspective, CancellationToken ct = default)
    {
        var groups = await ActiveGroupsAsync(householdId, ct);
        var today = await householdClock.TodayAsync(householdId, ct);
        var firstMonth = new DateOnly(today.Year, today.Month, 1);
        var until = firstMonth.AddMonths(MonthsAhead);
        bool Me(ReportPerspective p) => p == ReportPerspective.Me;
        long Pick(long total, long share) => Me(perspective) ? share : total;

        var sources = await LoadCommitmentSourcesAsync(householdId, groups, ct);
        var (plans, summaries, templates) = sources;
        var items = (await ProjectAsync(householdId, sources, viewerId, today, until, ct))
            .Where(i => Pick(i.TotalCents, i.ViewerShareCents) > 0)
            .ToList();

        var months = Enumerable.Range(0, MonthsAhead).Select(i =>
        {
            var month = firstMonth.AddMonths(i);
            var inMonth = items.Where(x => x.Date >= month && x.Date < month.AddMonths(1)).ToList();
            return new CommitmentMonth(
                month,
                inMonth.Where(x => x.Kind == ExpenseKind.Installment).Sum(x => Pick(x.TotalCents, x.ViewerShareCents)),
                inMonth.Where(x => x.Kind == ExpenseKind.Recurring).Sum(x => Pick(x.TotalCents, x.ViewerShareCents)),
                inMonth);
        }).ToList();

        var planRows = plans.Select(p =>
            {
                var summary = summaries[p.Id];
                var terms = p.ToTerms();
                var upcoming = summary.Slots.Where(s => s.Status == InstallmentSlotStatus.Upcoming).ToList();
                long ShareOf(int n) => terms.Allocations(p.Segments, n).FirstOrDefault(a => a.UserId == viewerId)?.Cents ?? 0;
                var next = upcoming.FirstOrDefault();
                return new PlanProgress(
                    p.Id, p.Description, GroupIcons.Display(groups[p.ExpenseGroupId].Icon),
                    summary.Slots.Count(s => s.Status == InstallmentSlotStatus.Created), summary.Slots.Count,
                    next is null ? 0 : Pick(next.Cents, ShareOf(next.Number)),
                    upcoming.Sum(s => Pick(s.Cents, ShareOf(s.Number))),
                    summary.Slots.Max(s => s.DueDate));
            })
            .Where(r => r.RemainingCents > 0)
            .OrderBy(r => r.EndDate).ThenBy(r => r.Description)
            .ToList();

        var recurringRows = templates.Select(t =>
            {
                var amount = Pick(t.FundingSources.Sum(f => f.Cents), t.Allocations.FirstOrDefault(a => a.UserId == viewerId)?.Cents ?? 0);
                return new RecurringCost(
                    t.Id, t.Description, GroupIcons.Display(groups[t.ExpenseGroupId].Icon), t.Schedule.Frequency, amount,
                    CommitmentProjector.MonthlyCost(t.Schedule.Frequency, amount),
                    CommitmentProjector.YearlyCost(t.Schedule.Frequency, amount),
                    t.Status == RecurringExpenseStatus.Paused);
            })
            .Where(r => r.AmountCents > 0)
            .OrderBy(r => r.IsPaused).ThenByDescending(r => r.YearlyCents).ThenBy(r => r.Description)
            .ToList();

        var monthlyFixed = recurringRows.Where(r => !r.IsPaused).Sum(r => r.MonthlyCents) + planRows.Sum(r => r.NextCents);

        var payoff = PayoffBuilder.Build(
            plans.SelectMany(p =>
            {
                var terms = p.ToTerms();
                return summaries[p.Id].Slots
                    .Where(s => s.Status == InstallmentSlotStatus.Upcoming)
                    .Select(s => new PayoffSlot(p.Id, p.Description, s.DueDate, Pick(s.Cents,
                        terms.Allocations(p.Segments, s.Number).FirstOrDefault(a => a.UserId == viewerId)?.Cents ?? 0)));
            }).ToList(),
            today);

        var (historyFrom, historyTo) = KindHistoryBuilder.Window(today);
        var history = KindHistoryBuilder.Build(
            await LoadRowsAsync(householdId, groups, historyFrom, historyTo, ct), perspective, viewerId, today);

        return new CommitmentsReport(perspective, monthlyFixed, months, planRows, recurringRows, payoff, history);
    }

    private sealed record CommitmentSources(
        List<InstallmentPlanDocument> Plans,
        Dictionary<Guid, InstallmentPlanSummary> Summaries,
        List<RecurringExpenseDocument> Templates);

    // Active plans with their slots and templates not ended, of live groups.
    private async Task<CommitmentSources> LoadCommitmentSourcesAsync(
        Guid householdId, Dictionary<Guid, ExpenseGroupDocument> groups, CancellationToken ct)
    {
        var plans = (await querySession.Query<InstallmentPlanDocument>()
                .Where(p => p.HouseholdId == householdId && p.Status == InstallmentPlanStatus.Active)
                .ToListAsync(ct))
            .Where(p => groups.ContainsKey(p.ExpenseGroupId)).ToList();
        var planIds = plans.Select(p => p.Id).ToList();
        var installments = planIds.Count == 0
            ? []
            : await querySession.Query<ExpenseReadModel>()
                .Where(e => e.InstallmentPlanId != null && e.InstallmentPlanId.Value.IsOneOf(planIds))
                .ToListAsync(ct);
        var summaries = plans.ToDictionary(
            p => p.Id, p => InstallmentPlanSummaries.Build(p, installments.Where(e => e.InstallmentPlanId == p.Id).ToList()));

        var templates = (await querySession.Query<RecurringExpenseDocument>()
                .Where(t => t.HouseholdId == householdId && t.Status != RecurringExpenseStatus.Ended)
                .ToListAsync(ct))
            .Where(t => groups.ContainsKey(t.ExpenseGroupId)).ToList();
        return new CommitmentSources(plans, summaries, templates);
    }

    // Created means any expense for the number exists, voided ones included: the sweep never recreates those.
    private async Task<IReadOnlyList<CommittedItem>> ProjectAsync(
        Guid householdId, CommitmentSources sources, Guid viewerId, DateOnly today, DateOnly until, CancellationToken ct)
    {
        var zone = await householdClock.ZoneAsync(householdId, ct);
        return CommitmentProjector.Project(
            sources.Plans.Select(p => (p, (IReadOnlySet<int>)sources.Summaries[p.Id].Slots
                .Where(s => s.Status != InstallmentSlotStatus.Upcoming).Select(s => s.Number).ToHashSet())).ToList(),
            sources.Templates.Where(t => t.Status == RecurringExpenseStatus.Active)
                .Select(t => new CommitmentTemplate(t.Id, t.Description, t.Schedule, t.FundingSources.Sum(f => f.Cents), t.Allocations))
                .ToList(),
            time.GetUtcNow(), today, until, zone, viewerId);
    }

    private Task<Dictionary<Guid, ExpenseGroupDocument>> ActiveGroupsAsync(Guid householdId, CancellationToken ct) =>
        ReportQueries.ActiveGroupsAsync(querySession, householdId, ct);

    private Task<IReadOnlyList<ReportRow>> LoadRowsAsync(
        Guid householdId, Dictionary<Guid, ExpenseGroupDocument> groups, DateOnly from, DateOnly to, CancellationToken ct) =>
        ReportQueries.RowsAsync(querySession, householdId, groups, from, to, ct);

    private async Task<Dictionary<Guid, ExpenseCategoryDto>> LoadCategoriesAsync(Guid householdId, CancellationToken ct) =>
        (await querySession.Query<ExpenseCategoryDocument>().Where(c => c.HouseholdId == householdId).ToListAsync(ct))
        .ToDictionary(c => c.Id, ExpenseCategoryService.ToDto);
}
