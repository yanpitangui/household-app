using HouseholdApp.Application.Modules.Expenses.Application.Ports;
using HouseholdApp.Application.Modules.Expenses.Application.Reports;
using HouseholdApp.Application.Modules.Expenses.Domain;
using HouseholdApp.Application.Modules.Expenses.Infrastructure.CompiledQueries;
using HouseholdApp.Application.Modules.Expenses.Infrastructure.Projections;
using HouseholdApp.Application.Modules.Identity.Application.Ports;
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
    IHouseholdClock householdClock) : IExpenseReports
{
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
            && (filter.CategoryId is null || r.CategoryId == filter.CategoryId);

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

    private async Task<Dictionary<Guid, ExpenseGroupDocument>> ActiveGroupsAsync(Guid householdId, CancellationToken ct) =>
        (await querySession.QueryAsync(new ExpenseGroupsForHousehold { HouseholdId = householdId }, ct)).ToDictionary(g => g.Id);

    // Expense dates are calendar dates stored at midnight UTC, so the UTC date is the expense's day.
    private async Task<IReadOnlyList<ReportRow>> LoadRowsAsync(
        Guid householdId, Dictionary<Guid, ExpenseGroupDocument> groups, DateOnly from, DateOnly to, CancellationToken ct)
    {
        if (groups.Count == 0) return [];
        var groupIds = groups.Keys.ToList();
        var fromAt = new DateTimeOffset(from, TimeOnly.MinValue, TimeSpan.Zero);
        var toAt = new DateTimeOffset(to, TimeOnly.MinValue, TimeSpan.Zero);
        var expenses = await querySession.Query<ExpenseReadModel>()
            .Where(e => e.HouseholdId == householdId && !e.IsVoided && e.ExpenseGroupId.IsOneOf(groupIds)
                && e.Date >= fromAt && e.Date < toAt)
            .ToListAsync(ct);
        return expenses.Select(e => new ReportRow(
                e.Id, e.Description, DateOnly.FromDateTime(e.Date.UtcDateTime), e.TotalCents, e.FundingSources, e.Allocations,
                e.ExpenseGroupId, e.CategoryId))
            .ToList();
    }

    private async Task<Dictionary<Guid, ExpenseCategoryDto>> LoadCategoriesAsync(Guid householdId, CancellationToken ct) =>
        (await querySession.Query<ExpenseCategoryDocument>().Where(c => c.HouseholdId == householdId).ToListAsync(ct))
        .ToDictionary(c => c.Id, ExpenseCategoryService.ToDto);
}
