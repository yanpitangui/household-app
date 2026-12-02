using HouseholdApp.Application.Modules.Expenses.Application.Ports;
using HouseholdApp.Application.Modules.Expenses.Application.Reports;
using HouseholdApp.Application.Shared.Time;
using Marten;
using ZiggyCreatures.Caching.Fusion;

namespace HouseholdApp.Application.Modules.Expenses.Application.Operations;

internal sealed class YearReviewService(IQuerySession querySession, IHouseholdClock householdClock) : IYearReviews
{
    public async Task<YearReview> GetAsync(
        Guid householdId, Guid viewerId, int year, ReportPerspective perspective, CancellationToken ct = default)
    {
        var groups = await ReportQueries.ActiveGroupsAsync(querySession, householdId, ct);
        var rows = await ReportQueries.RowsAsync(querySession, householdId, groups, new DateOnly(year - 1, 1, 1), new DateOnly(year + 1, 1, 1), ct);
        var settlements = await ReportQueries.SettlementsAsync(querySession, householdId, groups, ct);
        var today = await householdClock.TodayAsync(householdId, ct);
        return YearReviewBuilder.Build(rows, settlements, year, perspective, viewerId, today);
    }
}

/// <summary>
/// One entry per household, year, perspective and viewer, tagged with the household so expense and settlement events
/// clear it. A running year is rebuilt when the household's day changes, since it compares with last year to date.
/// </summary>
internal sealed class CachingYearReviews(IYearReviews inner, IFusionCache cache, IHouseholdClock clock) : IYearReviews
{
    private static readonly FusionCacheEntryOptions EntryOptions = new()
    {
        Duration = TimeSpan.FromHours(6), AllowBackgroundDistributedCacheOperations = true, AllowBackgroundBackplaneOperations = true
    };

    public async Task<YearReview> GetAsync(
        Guid householdId, Guid viewerId, int year, ReportPerspective perspective, CancellationToken ct = default)
    {
        var key = ExpenseSummaryCacheKeys.Year(householdId, year, perspective, viewerId);
        string[] tags = [ExpenseSummaryCacheKeys.Household(householdId)];
        var review = await cache.GetOrSetAsync<YearReview>(
            key, async (_, token) => await inner.GetAsync(householdId, viewerId, year, perspective, token),
            options: EntryOptions, tags: tags, token: ct);

        var today = await clock.TodayAsync(householdId, ct);
        if (review.Today == today || (review.Today.Year != year && today.Year != year)) return review;
        review = await inner.GetAsync(householdId, viewerId, year, perspective, ct);
        await cache.SetAsync(key, review, EntryOptions, tags, ct);
        return review;
    }
}
