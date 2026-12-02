using HouseholdApp.Application.Modules.Home.Application.Ports;
using HouseholdApp.Application.Shared.Time;
using ZiggyCreatures.Caching.Fusion;

namespace HouseholdApp.Application.Modules.Home.Application.Operations;

/// <summary>
/// One entry per viewer, tagged with the household so any change in it clears every member's home at once. An entry
/// computed on an earlier household day is rebuilt, since overdue tasks, the week ahead and the month pace move with
/// the date and no event announces that.
/// </summary>
internal sealed class CachingHomeDashboard(IHomeDashboard inner, IFusionCache cache, IHouseholdClock clock) : IHomeDashboard
{
    // A backstop for writes that publish no event; events clear entries long before it.
    private static readonly FusionCacheEntryOptions EntryOptions = new()
    {
        Duration = TimeSpan.FromMinutes(10), AllowBackgroundDistributedCacheOperations = true, AllowBackgroundBackplaneOperations = true
    };

    public async Task<HomeDashboard> GetAsync(Guid householdId, Guid viewerId, CancellationToken ct = default)
    {
        var key = HomeCacheKeys.Dashboard(householdId, viewerId);
        string[] tags = [HomeCacheKeys.Household(householdId)];
        var dashboard = await cache.GetOrSetAsync<HomeDashboard>(
            key, async (_, token) => await inner.GetAsync(householdId, viewerId, token), options: EntryOptions, tags: tags, token: ct);

        if (dashboard.Today == await clock.TodayAsync(householdId, ct)) return dashboard;
        dashboard = await inner.GetAsync(householdId, viewerId, ct);
        await cache.SetAsync(key, dashboard, EntryOptions, tags, ct);
        return dashboard;
    }
}

public static class HomeCacheKeys
{
    public static string Dashboard(Guid householdId, Guid userId) => $"home:{householdId}:{userId}";
    public static string Household(Guid householdId) => $"home:{householdId}";
}
