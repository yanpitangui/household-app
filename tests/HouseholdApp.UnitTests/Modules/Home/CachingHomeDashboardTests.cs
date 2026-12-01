using HouseholdApp.Application.Modules.Expenses.Application.Ports;
using HouseholdApp.Application.Modules.Home.Application.Operations;
using HouseholdApp.Application.Modules.Home.Application.Ports;
using HouseholdApp.Application.Shared.Time;
using ZiggyCreatures.Caching.Fusion;

namespace HouseholdApp.UnitTests.Modules.Home;

public sealed class CachingHomeDashboardTests
{
    private sealed class Clock : IHouseholdClock
    {
        public DateOnly Today { get; set; } = new(2026, 12, 1);
        public Task<TimeZoneInfo> ZoneAsync(Guid householdId, CancellationToken ct = default) => Task.FromResult(TimeZoneInfo.Utc);
        public Task<DateOnly> TodayAsync(Guid householdId, CancellationToken ct = default) => Task.FromResult(Today);
    }

    private sealed class CountingDashboard(Clock clock) : IHomeDashboard
    {
        public int Calls { get; private set; }

        public Task<HomeDashboard> GetAsync(Guid householdId, Guid viewerId, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(new HomeDashboard(
                clock.Today, Calls, new HomeTasks(0, 0), [], [],
                new MonthGlance(clock.Today, clock.Today, 0, 0, 0, null, 0, false)));
        }
    }

    [Test]
    public async Task Serves_from_cache_until_the_household_day_changes()
    {
        var clock = new Clock();
        var inner = new CountingDashboard(clock);
        using var cache = new FusionCache(new FusionCacheOptions());
        var sut = new CachingHomeDashboard(inner, cache, clock);
        var (h, u) = (Guid.NewGuid(), Guid.NewGuid());

        await sut.GetAsync(h, u);
        await sut.GetAsync(h, u);
        await Assert.That(inner.Calls).IsEqualTo(1);

        clock.Today = clock.Today.AddDays(1);
        var next = await sut.GetAsync(h, u);
        await Assert.That(next.Today).IsEqualTo(clock.Today);
        await sut.GetAsync(h, u);
        await Assert.That(inner.Calls).IsEqualTo(2);
    }

    [Test]
    public async Task Removing_the_household_tag_clears_every_members_entry()
    {
        var clock = new Clock();
        var inner = new CountingDashboard(clock);
        using var cache = new FusionCache(new FusionCacheOptions());
        var sut = new CachingHomeDashboard(inner, cache, clock);
        var h = Guid.NewGuid();
        var (ana, bia) = (Guid.NewGuid(), Guid.NewGuid());

        await sut.GetAsync(h, ana);
        await sut.GetAsync(h, bia);
        await cache.RemoveByTagAsync(HomeCacheKeys.Household(h));
        await sut.GetAsync(h, ana);
        await sut.GetAsync(h, bia);

        await Assert.That(inner.Calls).IsEqualTo(4);
    }
}
