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

    // Summed in the database so a chart that needs the running balance never loads the household's whole history.
    public static async Task<long> ViewerNetBeforeAsync(
        IQuerySession session, Guid householdId, IReadOnlyCollection<Guid> groupIds, DateOnly before, Guid viewerId,
        CancellationToken ct)
    {
        if (groupIds.Count == 0) return 0;
        var table = session.DocumentStore.Options.Schema.For<ExpenseReadModel>();
        var sql = $"""
            SELECT COALESCE(SUM(
                COALESCE((SELECT SUM((f ->> 'Cents')::bigint) FROM jsonb_array_elements(d.data -> 'FundingSources') f
                          WHERE (f ->> 'UserId')::uuid = ?), 0)
              - COALESCE((SELECT SUM((a ->> 'Cents')::bigint) FROM jsonb_array_elements(d.data -> 'Allocations') a
                          WHERE (a ->> 'UserId')::uuid = ?), 0)), 0)::bigint
            FROM {table} d
            WHERE (d.data ->> 'HouseholdId')::uuid = ?
              AND NOT (d.data ->> 'IsVoided')::boolean
              AND (d.data ->> 'ExpenseGroupId')::uuid = ANY(?)
              AND (d.data ->> 'Date')::timestamptz < ?
            """;
        var net = await session.QueryAsync<long>(sql, ct, viewerId, viewerId, householdId, groupIds.ToArray(), StartOf(before));
        return net.Single();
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
