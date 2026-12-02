using HouseholdApp.Application.Modules.Expenses.Application.Ports;
using HouseholdApp.Application.Modules.Expenses.Application.Reports;
using HouseholdApp.Application.Modules.Expenses.Infrastructure.CompiledQueries;
using HouseholdApp.Application.Modules.Expenses.Infrastructure.Projections;
using Marten;

namespace HouseholdApp.Application.Modules.Expenses.Application.Operations;

internal sealed class GroupSummaryService(IQuerySession querySession) : IGroupSummaries
{
    public async Task<GroupSummary?> GetAsync(Guid householdId, Guid groupId, CancellationToken ct = default)
    {
        var groups = await querySession.QueryAsync(new ExpenseGroupsForHousehold { HouseholdId = householdId }, ct);
        if (groups.All(g => g.Id != groupId)) return null;

        var expenses = await querySession.Query<ExpenseReadModel>()
            .Where(e => e.HouseholdId == householdId && e.ExpenseGroupId == groupId && !e.IsVoided)
            .ToListAsync(ct);
        // Expense dates are calendar dates stored at midnight UTC.
        return GroupSummaryBuilder.Build(expenses.Select(e => new ReportRow(
            e.Id, e.Description, DateOnly.FromDateTime(e.Date.UtcDateTime), e.TotalCents, e.FundingSources, e.Allocations,
            e.ExpenseGroupId, e.CategoryId)).ToList());
    }
}

/// <summary>One entry per group, tagged with its household so expense events clear it (see ExpenseSummaryCacheInvalidationHandler).</summary>
internal sealed class CachingGroupSummaries(IGroupSummaries inner, ZiggyCreatures.Caching.Fusion.IFusionCache cache) : IGroupSummaries
{
    // A backstop only: every write that changes a summary publishes an event that clears it.
    private static readonly ZiggyCreatures.Caching.Fusion.FusionCacheEntryOptions EntryOptions = new()
    {
        Duration = TimeSpan.FromHours(6), AllowBackgroundDistributedCacheOperations = true, AllowBackgroundBackplaneOperations = true
    };

    public async Task<GroupSummary?> GetAsync(Guid householdId, Guid groupId, CancellationToken ct = default) =>
        await cache.GetOrSetAsync<GroupSummary?>(
            ExpenseSummaryCacheKeys.Group(householdId, groupId),
            async (_, token) => await inner.GetAsync(householdId, groupId, token),
            options: EntryOptions, tags: [ExpenseSummaryCacheKeys.Household(householdId)], token: ct);
}

public static class ExpenseSummaryCacheKeys
{
    public static string Group(Guid householdId, Guid groupId) => $"expenses:group-summary:{householdId}:{groupId}";
    public static string Household(Guid householdId) => $"expenses:summaries:{householdId}";

    public static string Year(Guid householdId, int year, ReportPerspective perspective, Guid viewerId) =>
        $"expenses:year:{householdId}:{year}:{perspective}:{viewerId}";
}
