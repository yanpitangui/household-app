using HouseholdApp.Application.Modules.Expenses.Application.Reports;
using HouseholdApp.Application.Modules.Expenses.Infrastructure.CompiledQueries;
using HouseholdApp.Application.Modules.Expenses.Infrastructure.Projections;
using Marten;

namespace HouseholdApp.Application.Modules.Expenses.Application.Operations;

/// <summary>The reads every report shares: live groups, their live expenses as rows, and their settlements.</summary>
internal static class ReportQueries
{
    public static async Task<Dictionary<Guid, ExpenseGroupDocument>> ActiveGroupsAsync(
        IQuerySession session, Guid householdId, CancellationToken ct) =>
        (await session.QueryAsync(new ExpenseGroupsForHousehold { HouseholdId = householdId }, ct)).ToDictionary(g => g.Id);

    // Expense dates are calendar dates stored at midnight UTC, so the UTC date is the expense's day.
    public static async Task<IReadOnlyList<ReportRow>> RowsAsync(
        IQuerySession session, Guid householdId, Dictionary<Guid, ExpenseGroupDocument> groups, DateOnly from, DateOnly to,
        CancellationToken ct)
    {
        if (groups.Count == 0) return [];
        var groupIds = groups.Keys.ToList();
        var fromAt = StartOf(from);
        var toAt = StartOf(to);
        var expenses = await session.Query<ExpenseReadModel>()
            .Where(e => e.HouseholdId == householdId && !e.IsVoided && e.ExpenseGroupId.IsOneOf(groupIds)
                && e.Date >= fromAt && e.Date < toAt)
            .ToListAsync(ct);
        return expenses.Select(ToRow).ToList();
    }

    public static ReportRow ToRow(ExpenseReadModel e) => new(
        e.Id, e.Description, DateOnly.FromDateTime(e.Date.UtcDateTime), e.TotalCents, e.FundingSources, e.Allocations,
        e.ExpenseGroupId, e.CategoryId, CommitmentProjector.KindOf(e.RecurringExpenseId, e.InstallmentPlanId));

    public static DateTimeOffset StartOf(DateOnly day) => new(day, TimeOnly.MinValue, TimeSpan.Zero);

    public static async Task<IReadOnlyList<SettlementRow>> SettlementsAsync(
        IQuerySession session, Guid householdId, Dictionary<Guid, ExpenseGroupDocument> groups, CancellationToken ct)
    {
        if (groups.Count == 0) return [];
        var groupIds = groups.Keys.ToList();
        return (await session.Query<SettlementReadModel>()
                .Where(s => s.HouseholdId == householdId && s.ExpenseGroupId != null && s.ExpenseGroupId.Value.IsOneOf(groupIds))
                .ToListAsync(ct))
            .Select(s => new SettlementRow(
                DateOnly.FromDateTime(s.Date.UtcDateTime), s.PayerId, s.RecipientId, s.Cents, s.IsOffset,
                s.HouseholdSettlementId, s.HouseholdSettlementCents, s.IsHouseholdLead))
            .ToList();
    }
}
