using HouseholdApp.Application.Modules.Expenses.Application.Ports;
using HouseholdApp.Application.Modules.Expenses.Application.Reports;
using HouseholdApp.Application.Modules.Expenses.Domain;
using HouseholdApp.Application.Modules.Expenses.Infrastructure.CompiledQueries;
using HouseholdApp.Application.Modules.Expenses.Infrastructure.Projections;
using HouseholdApp.Application.Modules.Households.Application.Ports;
using HouseholdApp.Application.Modules.Identity.Application.Ports;
using HouseholdApp.Application.Shared.Time;
using Marten;

namespace HouseholdApp.Application.Modules.Expenses.Application.Operations;

/// <summary>
/// Reads everything the home needs from Expenses in one batched round trip, plus one more for installment links when
/// the household has active plans. Upcoming and balances are built by the same code as their own pages.
/// </summary>
internal sealed class ExpenseHomeSummaryService(
    IQuerySession querySession,
    IUserQuery userQuery,
    IHouseholdQueries householdQueries,
    IHouseholdClock householdClock,
    TimeProvider timeProvider) : IExpenseHomeSummary
{
    public async Task<ExpenseHomeSummary> GetAsync(Guid householdId, Guid viewerId, CancellationToken ct = default)
    {
        var today = await householdClock.TodayAsync(householdId, ct);
        var zone = await householdClock.ZoneAsync(householdId, ct);
        var (from, to) = GlanceWindow(today);
        var (fromAt, toAt) = (ReportQueries.StartOf(from), ReportQueries.StartOf(to));

        // Membership lives in another module's tables, on its own connection, so it loads while the batch runs.
        var membersTask = householdQueries.GetMembersAsync(householdId, ct);

        var batch = querySession.CreateBatchQuery();
        var groupsTask = batch.Query(new ExpenseGroupsForHousehold { HouseholdId = householdId });
        var ledgerTask = batch.Load<HouseholdLedger>(householdId);
        var plansTask = batch.Query<InstallmentPlanDocument>()
            .Where(p => p.HouseholdId == householdId && p.Status == InstallmentPlanStatus.Active)
            .ToList();
        var templatesTask = batch.Query<RecurringExpenseDocument>()
            .Where(t => t.HouseholdId == householdId && t.Status == RecurringExpenseStatus.Active)
            .ToList();
        var expensesTask = batch.Query<ExpenseReadModel>()
            .Where(e => e.HouseholdId == householdId && !e.IsVoided && e.Date >= fromAt && e.Date < toAt)
            .ToList();
        var categoriesTask = batch.Query<ExpenseCategoryDocument>()
            .Where(c => c.HouseholdId == householdId)
            .ToList();
        await batch.Execute(ct);

        var groups = (await groupsTask).ToDictionary(g => g.Id);
        var ledger = await ledgerTask ?? new HouseholdLedger { Id = householdId };
        var plans = (await plansTask).Where(p => groups.ContainsKey(p.ExpenseGroupId)).ToList();
        var templates = (await templatesTask).Where(t => groups.ContainsKey(t.ExpenseGroupId)).ToList();
        var rows = (await expensesTask).Where(e => groups.ContainsKey(e.ExpenseGroupId)).Select(ReportQueries.ToRow).ToList();
        var categories = (await categoriesTask).ToDictionary(c => c.Id, ExpenseCategoryService.ToDto);

        var links = await ExpenseQueryService.LoadPlanLinksAsync(querySession, plans, ct);
        var upcoming = ExpenseQueryService.BuildUpcoming(
            plans, links, templates, timeProvider.GetUtcNow(), today, zone, viewerId);
        var pairs = ExpenseQueryService.LivePairs(ledger, groups.Keys.ToHashSet());

        var profiles = (await userQuery.GetByIdsAsync(
                ExpenseQueryService.PairUserIds(pairs).Concat(ExpenseQueryService.UpcomingPayerIds(upcoming)).Distinct(), ct))
            .ToDictionary(p => p.Id);
        var members = (await membersTask).Select(m => m.UserId).ToHashSet();

        return new ExpenseHomeSummary(
            ExpenseQueryService.NameUpcoming(upcoming, groups, profiles),
            ExpenseQueryService.ToViewerBalances(pairs, viewerId, profiles, members),
            BuildMonthGlance(rows, today, categories));
    }

    /// <summary>The days a month glance reads: the comparison months before the current one, through its end.</summary>
    internal static (DateOnly From, DateOnly To) GlanceWindow(DateOnly today)
    {
        var month = ReportPeriod.Containing(ReportGranularity.Month, today);
        return (month.Shift(-InsightsBuilder.ComparisonPeriods).Start, month.End);
    }

    /// <summary>The current month so far against the usual month on the same day, and the category it spent most on.</summary>
    internal static MonthGlance BuildMonthGlance(
        IReadOnlyList<ReportRow> rows, DateOnly today, IReadOnlyDictionary<Guid, ExpenseCategoryDto> categories)
    {
        var month = ReportPeriod.Containing(ReportGranularity.Month, today);
        var pace = InsightsBuilder.Build(rows, month, ReportPerspective.Household, Guid.Empty, today).Pace!;
        var day = today.DayNumber - month.Start.DayNumber;

        var top = rows.Where(r => month.Contains(r.Date) && r.Date <= today)
            .GroupBy(r => r.CategoryId)
            .Select(g => (Id: g.Key, Cents: g.Sum(r => r.TotalCents)))
            .OrderByDescending(c => c.Cents).ThenBy(c => c.Id)
            .FirstOrDefault();

        return new MonthGlance(
            month.Start, today, pace.Actual[day] ?? 0, pace.Average[day], pace.ComparisonMonths,
            top.Id is { } id ? categories.GetValueOrDefault(id) : null, top.Cents, top.Cents > 0 && top.Id is null);
    }
}
