using HouseholdApp.Application.Modules.Expenses.Domain;

namespace HouseholdApp.Application.Modules.Expenses.Application.Reports;

public sealed record GroupMemberSpend(Guid UserId, long PaidCents, long ShareCents);

public sealed record GroupCategorySpend(Guid? CategoryId, long Cents, int Count);

/// <summary>
/// A group's whole history at a glance: ids and amounts only, so names (which change without events) are read when
/// shown. First and Last are null for a group with no expenses.
/// </summary>
public sealed record GroupSummary(
    long TotalCents, int Count, DateOnly? First, DateOnly? Last,
    IReadOnlyList<GroupMemberSpend> Members, IReadOnlyList<GroupCategorySpend> Categories)
{
    public int Days => First is { } f && Last is { } l ? l.DayNumber - f.DayNumber + 1 : 0;
    public long PerDayCents => Days == 0 ? 0 : TotalCents / Days;
}

public static class GroupSummaryBuilder
{
    public const int TopCategories = 5;

    public static GroupSummary Build(IReadOnlyList<ReportRow> rows)
    {
        if (rows.Count == 0) return new GroupSummary(0, 0, null, null, [], []);

        var paid = rows.SelectMany(r => r.FundingSources).GroupBy(f => f.UserId).ToDictionary(g => g.Key, g => g.Sum(f => f.Cents));
        var share = rows.SelectMany(r => r.Allocations).GroupBy(a => a.UserId).ToDictionary(g => g.Key, g => g.Sum(a => a.Cents));
        var members = paid.Keys.Union(share.Keys)
            .Select(id => new GroupMemberSpend(id, paid.GetValueOrDefault(id), share.GetValueOrDefault(id)))
            .OrderByDescending(m => m.PaidCents).ThenBy(m => m.UserId)
            .ToList();

        var categories = rows.GroupBy(r => r.CategoryId)
            .Select(g => new GroupCategorySpend(g.Key, g.Sum(r => r.TotalCents), g.Count()))
            .OrderByDescending(c => c.Cents).ThenBy(c => c.CategoryId)
            .Take(TopCategories)
            .ToList();

        return new GroupSummary(
            rows.Sum(r => r.TotalCents), rows.Count, rows.Min(r => r.Date), rows.Max(r => r.Date), members, categories);
    }
}
