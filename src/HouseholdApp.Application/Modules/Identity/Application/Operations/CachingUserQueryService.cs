using HouseholdApp.Application.Modules.Identity.Application.Ports;
using ZiggyCreatures.Caching.Fusion;

namespace HouseholdApp.Application.Modules.Identity.Application.Operations;

internal sealed class CachingUserQueryService(IUserQuery inner, IFusionCache cache) : IUserQuery
{
    private static readonly FusionCacheEntryOptions EntryOptions = new()
    {
        Duration = TimeSpan.FromDays(1), AllowBackgroundDistributedCacheOperations = true, AllowBackgroundBackplaneOperations = true
    };

    public async Task<UserProfile?> GetBySubjectAsync(string subject, CancellationToken ct = default) =>
        await cache.GetOrSetAsync<UserProfile?>(
            UserCacheKeys.BySubject(subject),
            token => inner.GetBySubjectAsync(subject, token),
            EntryOptions,
            token: ct);

    public async Task<UserProfile?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        await cache.GetOrSetAsync<UserProfile?>(
            UserCacheKeys.ById(id),
            token => inner.GetByIdAsync(id, token),
            EntryOptions,
            token: ct);

    public async Task<IReadOnlyList<UserProfile>> GetByIdsAsync(IEnumerable<Guid> ids, CancellationToken ct = default)
    {
        var idList = ids.Distinct().ToList();
        var result = new List<UserProfile>();
        var missing = new List<Guid>();

        // A lookup the in-memory level misses waits on Redis, so all of them run together.
        var cached = await Task.WhenAll(
            idList.Select(id => cache.TryGetAsync<UserProfile>(UserCacheKeys.ById(id), token: ct).AsTask()));
        for (var i = 0; i < idList.Count; i++)
        {
            if (cached[i].HasValue) result.Add(cached[i].Value);
            else missing.Add(idList[i]);
        }

        if (missing.Count > 0)
        {
            var fetched = await inner.GetByIdsAsync(missing, ct);
            result.AddRange(fetched);
            await Task.WhenAll(fetched.Select(profile =>
                cache.SetAsync(UserCacheKeys.ById(profile.Id), profile, EntryOptions, token: ct).AsTask()));
        }

        return result;
    }
}
