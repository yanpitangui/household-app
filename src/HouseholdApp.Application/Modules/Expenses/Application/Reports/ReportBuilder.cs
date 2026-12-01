using HouseholdApp.Application.Modules.Expenses.Domain;

namespace HouseholdApp.Application.Modules.Expenses.Application.Reports;

/// <summary>An expense as reports see it: non-voided, in a group that still exists.</summary>
public sealed record ReportRow(
    Guid Id, string Description, DateOnly Date, long TotalCents, IReadOnlyList<FundingSource> FundingSources,
    IReadOnlyList<Allocation> Allocations, Guid GroupId, Guid? CategoryId, ExpenseKind Kind = ExpenseKind.OneOff);

public sealed record TrendPoint(ReportPeriod Period, long Cents, long PriorYearCents);

/// <summary>One bar of a breakdown; a null <see cref="Id"/> is "no category".</summary>
public sealed record Slice(Guid? Id, long Cents, int Count);

public sealed record TypeSlice(ExpenseKind Kind, long Cents, int Count);

public sealed record MemberSpend(Guid UserId, long PaidCents, long ShareCents);

public sealed record ReportTotals(
    ReportPeriod Period,
    ReportPerspective Perspective,
    long TotalCents,
    int Count,
    long PreviousCents,
    long SameLastYearCents,
    long? MonthlyAverageCents,
    IReadOnlyList<TrendPoint> Trend,
    IReadOnlyList<Slice> ByCategory,
    IReadOnlyList<Slice> ByGroup,
    IReadOnlyList<MemberSpend> Members,
    IReadOnlyList<TypeSlice> ByType);

/// <summary>Aggregates expense rows into one report; pure so period and perspective rules are tested without a database.</summary>
public static class ReportBuilder
{
    /// <summary>What an expense counts for: its full cost for the household, the viewer's allocation for "me".</summary>
    public static long Amount(ReportRow row, ReportPerspective perspective, Guid viewerId) =>
        perspective == ReportPerspective.Household
            ? row.TotalCents
            : row.Allocations.Where(a => a.UserId == viewerId).Sum(a => a.Cents);

    /// <summary>The window of dates <see cref="Build"/> needs: the trend plus the year before it, for the prior-year line.</summary>
    public static (DateOnly From, DateOnly To) Window(ReportPeriod period) =>
        (period.Trend()[0].Start.AddYears(-1), period.End);

    public static ReportTotals Build(
        IReadOnlyList<ReportRow> rows, ReportPeriod period, ReportPerspective perspective, Guid viewerId, DateOnly today)
    {
        var counted = rows
            .Select(r => (Row: r, Cents: Amount(r, perspective, viewerId)))
            .Where(x => x.Cents > 0)
            .ToList();

        long Sum(ReportPeriod p) => counted.Where(x => p.Contains(x.Row.Date)).Sum(x => x.Cents);

        var inPeriod = counted.Where(x => period.Contains(x.Row.Date)).ToList();
        var total = inPeriod.Sum(x => x.Cents);

        // A month needs no average; a quarter or year in progress averages over the months that have started.
        var elapsed = period.MonthsElapsed(today);
        long? average = period.Granularity == ReportGranularity.Month || elapsed == 0 ? null : total / elapsed;

        var trend = period.Trend().Select(p => new TrendPoint(p, Sum(p), Sum(p.SameLastYear))).ToList();

        static IReadOnlyList<Slice> Slices(IEnumerable<(ReportRow Row, long Cents)> items, Func<ReportRow, Guid?> key) =>
            items.GroupBy(x => key(x.Row))
                .Select(g => new Slice(g.Key, g.Sum(x => x.Cents), g.Count()))
                .OrderByDescending(s => s.Cents).ThenBy(s => s.Id)
                .ToList();

        // Paid vs share is about the whole household, whichever perspective the rest of the page shows.
        var periodRows = rows.Where(r => period.Contains(r.Date)).ToList();
        var members = periodRows.SelectMany(r => r.FundingSources.Select(f => f.UserId))
            .Concat(periodRows.SelectMany(r => r.Allocations.Select(a => a.UserId)))
            .Distinct()
            .Select(id => new MemberSpend(
                id,
                periodRows.Sum(r => r.FundingSources.Where(f => f.UserId == id).Sum(f => f.Cents)),
                periodRows.Sum(r => r.Allocations.Where(a => a.UserId == id).Sum(a => a.Cents))))
            .OrderByDescending(m => m.PaidCents).ThenBy(m => m.UserId)
            .ToList();

        return new ReportTotals(
            period, perspective, total, inPeriod.Count, Sum(period.Previous), Sum(period.SameLastYear), average, trend,
            Slices(inPeriod, r => r.CategoryId), Slices(inPeriod, r => r.GroupId), members,
            inPeriod.GroupBy(x => x.Row.Kind)
                .Select(g => new TypeSlice(g.Key, g.Sum(x => x.Cents), g.Count()))
                .OrderByDescending(t => t.Cents).ThenBy(t => t.Kind)
                .ToList());
    }
}
