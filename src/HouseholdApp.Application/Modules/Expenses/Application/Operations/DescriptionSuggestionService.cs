using HouseholdApp.Application.Modules.Expenses.Application.Ports;
using HouseholdApp.Application.Modules.Expenses.Domain;
using HouseholdApp.Application.Modules.Expenses.Infrastructure.Projections;
using Marten;
using ZiggyCreatures.Caching.Fusion;

namespace HouseholdApp.Application.Modules.Expenses.Application.Operations;

internal interface IDescriptionIndex
{
    Task<IReadOnlyList<StemUsage>> GetAsync(Guid householdId, CancellationToken ct = default);
}

public sealed record StemUsage(
    string Stem,
    string? MostUsedHandEnteredSpelling,
    int HandEnteredUses,
    double HandEnteredRecencyScore,
    DateTimeOffset? LastHandEnteredOn,
    Guid? MostUsedSpellingCategoryId,
    Guid? LatestStemCategoryId,
    IReadOnlyList<KeyUsage> Keys);

public sealed record KeyUsage(string Key, Guid? CategoryId);

internal sealed class DescriptionIndex(IQuerySession querySession, TimeProvider time) : IDescriptionIndex
{
    private const double HalfLifeDays = 90;

    public async Task<IReadOnlyList<StemUsage>> GetAsync(Guid householdId, CancellationToken ct = default)
    {
        var table = querySession.DocumentStore.Options.Schema.For<ExpenseReadModel>();
        var sql = $"""
            WITH e AS (
                SELECT d.data ->> 'DescriptionStem' AS stem,
                       d.data ->> 'DescriptionKey' AS key,
                       d.data ->> 'Description' AS description,
                       (d.data ->> 'CategoryId')::uuid AS category_id,
                       (d.data ->> 'Date')::timestamptz AS date,
                       (d.data ->> 'RecordedAt')::timestamptz AS recorded_at,
                       d.data ->> 'InstallmentPlanId' IS NULL AND d.data ->> 'RecurringExpenseId' IS NULL AS by_hand
                FROM {table} d
                WHERE (d.data ->> 'HouseholdId')::uuid = ?
                  AND NOT (d.data ->> 'IsVoided')::boolean
                  AND d.data ->> 'DescriptionKey' <> ''
            ), k AS (
                SELECT stem, key,
                       count(*) FILTER (WHERE by_hand) AS uses,
                       COALESCE(sum(power(0.5, greatest(0, extract(epoch FROM (?::timestamptz - date)) / 86400.0) / ?))
                                FILTER (WHERE by_hand), 0) AS score,
                       max(date) FILTER (WHERE by_hand) AS last_used,
                       (array_agg(trim(description) ORDER BY date DESC, recorded_at DESC) FILTER (WHERE by_hand))[1] AS description,
                       (array_agg(category_id ORDER BY date DESC, recorded_at DESC) FILTER (WHERE category_id IS NOT NULL))[1] AS category_id,
                       max(date) FILTER (WHERE category_id IS NOT NULL) AS categorized_date,
                       max(recorded_at) FILTER (WHERE category_id IS NOT NULL) AS categorized_recorded_at
                FROM e
                GROUP BY stem, key
            )
            SELECT jsonb_build_object(
                'Stem', stem,
                'MostUsedHandEnteredSpelling', (array_agg(description ORDER BY uses DESC, last_used DESC) FILTER (WHERE uses > 0))[1],
                'HandEnteredUses', sum(uses),
                'HandEnteredRecencyScore', sum(score),
                'LastHandEnteredOn', max(last_used),
                'MostUsedSpellingCategoryId', (array_agg(category_id ORDER BY uses DESC, last_used DESC) FILTER (WHERE uses > 0))[1],
                'LatestStemCategoryId', (array_agg(category_id ORDER BY categorized_date DESC, categorized_recorded_at DESC)
                                   FILTER (WHERE category_id IS NOT NULL))[1],
                'Keys', jsonb_agg(jsonb_build_object('Key', key, 'CategoryId', category_id)))
            FROM k
            GROUP BY stem
            """;
        return await querySession.QueryAsync<StemUsage>(sql, ct, householdId, time.GetUtcNow(), HalfLifeDays);
    }
}

internal sealed class CachingDescriptionIndex(IDescriptionIndex inner, IFusionCache cache) : IDescriptionIndex
{
    private static readonly FusionCacheEntryOptions EntryOptions = new()
    {
        Duration = TimeSpan.FromHours(6), AllowBackgroundDistributedCacheOperations = true, AllowBackgroundBackplaneOperations = true
    };

    public async Task<IReadOnlyList<StemUsage>> GetAsync(Guid householdId, CancellationToken ct = default) =>
        await cache.GetOrSetAsync<IReadOnlyList<StemUsage>>(
            $"expenses:descriptions:{householdId}",
            async (_, token) => await inner.GetAsync(householdId, token),
            options: EntryOptions, tags: [ExpenseSummaryCacheKeys.Household(householdId)], token: ct);
}

internal sealed class DescriptionSuggestionService(IDescriptionIndex index) : IDescriptionSuggestions
{
    public async Task<Guid?> SuggestCategoryAsync(Guid householdId, string description, CancellationToken ct = default)
    {
        var key = DescriptionKey.For(description);
        if (key.Length == 0) return null;
        var stem = DescriptionStem.For(description);
        var usage = (await index.GetAsync(householdId, ct)).FirstOrDefault(u => u.Stem == stem);
        return usage?.Keys.FirstOrDefault(k => k.Key == key)?.CategoryId ?? usage?.LatestStemCategoryId;
    }

    public async Task<IReadOnlyList<DescriptionSuggestion>> SuggestAsync(
        Guid householdId, string? text, int limit, CancellationToken ct = default)
    {
        var query = DescriptionKey.For(text);
        var squashed = query.Replace(" ", "");
        return (await index.GetAsync(householdId, ct))
            .Where(u => u.HandEnteredUses > 0 && u.MostUsedHandEnteredSpelling is not null)
            .Select(u => (Usage: u, Rank: Rank(u, query, squashed)))
            .Where(p => p.Rank != MatchRank.None)
            .OrderBy(p => p.Rank).ThenByDescending(p => p.Usage.HandEnteredRecencyScore).ThenByDescending(p => p.Usage.LastHandEnteredOn)
            .Take(limit)
            .Select(p => new DescriptionSuggestion(p.Usage.MostUsedHandEnteredSpelling!, p.Usage.MostUsedSpellingCategoryId ?? p.Usage.LatestStemCategoryId))
            .ToList();
    }

    private static MatchRank Rank(StemUsage usage, string query, string squashed)
    {
        if (query.Length == 0 || usage.Keys.Any(k => k.Key == query)) return MatchRank.Exact;
        if (usage.Stem.StartsWith(squashed, StringComparison.Ordinal)
            || usage.Keys.Any(k => k.Key.StartsWith(query, StringComparison.Ordinal))) return MatchRank.Prefix;
        return usage.Keys.Any(k => k.Key.Contains(" " + query, StringComparison.Ordinal)) ? MatchRank.WordPrefix : MatchRank.None;
    }

    private enum MatchRank { Exact, Prefix, WordPrefix, None }
}
