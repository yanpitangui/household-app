using HouseholdApp.Application.Modules.Expenses.Application.Export;
using HouseholdApp.Application.Modules.Expenses.Application.Ports;
using HouseholdApp.Application.Modules.Expenses.Domain;
using HouseholdApp.Application.Modules.Expenses.Infrastructure.Projections;
using HouseholdApp.Application.Modules.Identity.Application.Ports;
using HouseholdApp.Application.Shared.Time;
using Marten;

namespace HouseholdApp.Application.Modules.Expenses.Application.Operations;

/// <summary>
/// Builds exports from the same documents the ledger is projected from, so each group's "Total balance" is that
/// group's balance: every expense nets paid minus share, every settlement leg (offsets included) nets payer against
/// recipient as stored. A download is built on demand, never cached.
/// </summary>
internal sealed class ExpenseExportService(IQuerySession querySession, IUserQuery users, IHouseholdClock clock) : IExpenseExport
{
    public async Task<IReadOnlyList<GroupExport>> GroupsAsync(
        Guid householdId, Guid? groupId, Func<ExpenseCategoryDto, string> categoryName, CancellationToken ct = default)
    {
        var groups = (await ReportQueries.ActiveGroupsAsync(querySession, householdId, ct))
            .Where(g => groupId is null || g.Key == groupId)
            .ToDictionary();
        if (groups.Count == 0) return [];
        var groupIds = groups.Keys.ToList();

        var expenses = await querySession.Query<ExpenseReadModel>()
            .Where(e => e.HouseholdId == householdId && !e.IsVoided && e.ExpenseGroupId.IsOneOf(groupIds))
            .ToListAsync(ct);
        var settlements = await querySession.Query<SettlementReadModel>()
            .Where(s => s.HouseholdId == householdId && s.ExpenseGroupId != null && s.ExpenseGroupId.Value.IsOneOf(groupIds))
            .ToListAsync(ct);
        var categories = (await querySession.Query<ExpenseCategoryDocument>().Where(c => c.HouseholdId == householdId).ToListAsync(ct))
            .ToDictionary(c => c.Id, c => categoryName(ExpenseCategoryService.ToDto(c)));

        var userIds = expenses.SelectMany(e => e.FundingSources.Select(f => f.UserId).Concat(e.Allocations.Select(a => a.UserId)))
            .Concat(settlements.SelectMany(s => new[] { s.PayerId, s.RecipientId }))
            .Distinct().ToList();
        var names = (await users.GetByIdsAsync(userIds, ct)).ToDictionary(u => u.Id, u => u.DisplayName);
        string Name(Guid id) => names.GetValueOrDefault(id) ?? "?";

        return groups.Values.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).Select(g =>
        {
            var entries = expenses.Where(e => e.ExpenseGroupId == g.Id).Select(e => new ExportEntry(
                    DateOnly.FromDateTime(e.Date.UtcDateTime), e.RecordedAt, e.Description,
                    e.CategoryId is { } c ? categories.GetValueOrDefault(c) ?? "" : "",
                    e.TotalCents, Nets(e.FundingSources, e.Allocations)))
                .Concat(settlements.Where(s => s.ExpenseGroupId == g.Id).Select(s => new ExportEntry(
                    DateOnly.FromDateTime(s.Date.UtcDateTime), s.RecordedAt, $"{Name(s.PayerId)} paid {Name(s.RecipientId)}",
                    SplitwiseCsvWriter.PaymentCategory, s.Cents,
                    new Dictionary<Guid, long> { [s.PayerId] = s.Cents, [s.RecipientId] = -s.Cents })))
                .ToList();
            var members = entries.SelectMany(e => e.Nets.Keys).Distinct()
                .Select(id => new ExportMember(id, Name(id)))
                .OrderBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(m => m.UserId)
                .ToList();
            return new GroupExport(g.Name, members, entries);
        }).ToList();
    }

    private static Dictionary<Guid, long> Nets(IReadOnlyList<FundingSource> paid, IReadOnlyList<Allocation> share) =>
        paid.Select(f => (f.UserId, Cents: f.Cents)).Concat(share.Select(a => (a.UserId, Cents: -a.Cents)))
            .GroupBy(x => x.UserId)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Cents));

    public async Task<IReadOnlyList<CommitmentExportRow>> CommitmentsAsync(Guid householdId, CancellationToken ct = default)
    {
        var groups = await ReportQueries.ActiveGroupsAsync(querySession, householdId, ct);
        var zone = await clock.ZoneAsync(householdId, ct);

        var templates = (await querySession.Query<RecurringExpenseDocument>()
                .Where(t => t.HouseholdId == householdId && t.Status != RecurringExpenseStatus.Ended)
                .ToListAsync(ct))
            .Where(t => groups.ContainsKey(t.ExpenseGroupId))
            .Select(t => new CommitmentExportRow(
                CommitmentExportKind.Recurring, t.Description, groups[t.ExpenseGroupId].Name, t.FundingSources.Sum(f => f.Cents),
                t.Schedule.Frequency, DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(t.NextOccurrenceAt, zone).DateTime),
                null, null, t.Status == RecurringExpenseStatus.Paused));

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
        var planRows = plans.Select(p =>
        {
            var summary = InstallmentPlanSummaries.Build(p, installments.Where(e => e.InstallmentPlanId == p.Id).ToList());
            var next = summary.Slots.FirstOrDefault(s => s.Status == InstallmentSlotStatus.Upcoming);
            return new CommitmentExportRow(
                CommitmentExportKind.Installments, p.Description, groups[p.ExpenseGroupId].Name, next?.Cents ?? 0, null,
                next?.DueDate, summary.Slots.Count(s => s.Status == InstallmentSlotStatus.Created), p.Count, false);
        });

        return templates.Concat(planRows).ToList();
    }
}
