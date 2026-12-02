using HouseholdApp.Application.Modules.Expenses.Domain;

namespace HouseholdApp.Application.Modules.Expenses.Application.Reports;

/// <summary>Running totals by day of the year, this year (up to the period end or today) against last year.</summary>
public sealed record YearToDate(int Year, IReadOnlyList<long?> ThisYear, IReadOnlyList<long> LastYear)
{
    public long ThisYearCents => ThisYear.LastOrDefault(v => v is not null) ?? 0;
    public int DaysSoFar => ThisYear.Count(v => v is not null);
    public long LastYearSameDayCents => DaysSoFar == 0 ? 0 : LastYear[Math.Min(DaysSoFar, LastYear.Count) - 1];
}

/// <summary>A repeated description whose usual amount moved: the average of its earlier half against its later half.</summary>
public sealed record PriceTrend(string Description, int Count, long EarlierAverageCents, long RecentAverageCents)
{
    public decimal Change => EarlierAverageCents == 0 ? 0 : (RecentAverageCents - EarlierAverageCents) / (decimal)EarlierAverageCents;
}

/// <summary>Money flowing from a payer into a category (null: no category) in the period.</summary>
public sealed record PayerFlow(Guid PayerId, Guid? CategoryId, long Cents);

/// <summary>A category's descriptions for the treemap.</summary>
public sealed record TreeBranch(Guid? CategoryId, long Cents, IReadOnlyList<(string Description, long Cents)> Leaves);

/// <summary>A settlement as the member charts read it; legs of one household settle are grouped by their lead.</summary>
public sealed record SettlementRow(
    DateOnly Date, Guid PayerId, Guid RecipientId, long Cents, bool IsOffset, Guid? HouseholdSettlementId,
    long? HouseholdSettlementCents, bool IsHouseholdLead);

/// <summary>The viewer's position at the end of a month: positive means the others owe the viewer.</summary>
public sealed record BalancePoint(DateOnly Month, long Cents);

/// <summary>Cash the viewer paid to and received from others in a month (offset legs move no cash).</summary>
public sealed record SettlementMonth(DateOnly Month, long PaidCents, long ReceivedCents);

public static class MoreInsights
{
    public const int MonthsShown = 12;
    public const int PriceTrendMinCount = 4;
    public const decimal PriceTrendMinChange = 0.05m;
    public const int TreeLeaves = 8;

    public static YearToDate Ytd(IReadOnlyList<(ReportRow Row, long Cents)> counted, ReportPeriod period, DateOnly today)
    {
        var year = period.End.AddDays(-1).Year;
        long[] Running(int y, DateOnly through)
        {
            var start = new DateOnly(y, 1, 1);
            var days = new DateOnly(y + 1, 1, 1).DayNumber - start.DayNumber;
            var perDay = new long[days];
            foreach (var (row, cents) in counted.Where(x => x.Row.Date.Year == y && x.Row.Date <= through))
                perDay[row.Date.DayNumber - start.DayNumber] += cents;
            for (var d = 1; d < days; d++) perDay[d] += perDay[d - 1];
            return perDay;
        }

        // The selected period's end, or today while it is still running.
        var through = new[] { period.End.AddDays(-1), today }.Min();
        var thisYear = Running(year, through);
        var lastDay = through.Year < year ? -1 : through.DayNumber - new DateOnly(year, 1, 1).DayNumber;
        return new YearToDate(
            year,
            thisYear.Select((c, d) => d <= lastDay ? c : (long?)null).ToList(),
            Running(year - 1, new DateOnly(year - 1, 12, 31)));
    }

    /// <summary>Descriptions seen at least 4 times in the 12 months up to the period end whose average moved 5% or more.</summary>
    public static IReadOnlyList<PriceTrend> PriceTrends(IReadOnlyList<(ReportRow Row, long Cents)> counted, ReportPeriod period)
    {
        var from = period.End.AddMonths(-MonthsShown);
        return counted.Where(x => x.Row.Date >= from && x.Row.Date < period.End)
            .GroupBy(x => DescriptionKey.For(x.Row.Description))
            .Where(g => g.Key.Length > 0 && g.Count() >= PriceTrendMinCount)
            .Select(g =>
            {
                var ordered = g.OrderBy(x => x.Row.Date).ToList();
                var half = ordered.Count / 2;
                var earlier = ordered.Take(half).ToList();
                var recent = ordered.Skip(ordered.Count - half).ToList();
                return new PriceTrend(
                    ordered[^1].Row.Description.Trim(), ordered.Count,
                    earlier.Sum(x => x.Cents) / earlier.Count, recent.Sum(x => x.Cents) / recent.Count);
            })
            .Where(t => Math.Abs(t.Change) >= PriceTrendMinChange)
            .OrderByDescending(t => Math.Abs(t.Change)).ThenBy(t => t.Description)
            .Take(8)
            .ToList();
    }

    /// <summary>Who paid for what: each funding source flows into the expense's category. Household amounts only.</summary>
    public static IReadOnlyList<PayerFlow> Flows(IReadOnlyList<ReportRow> rows, ReportPeriod period) =>
        rows.Where(r => period.Contains(r.Date))
            .SelectMany(r => r.FundingSources.Select(f => (f.UserId, r.CategoryId, f.Cents)))
            .GroupBy(x => (x.UserId, x.CategoryId))
            .Select(g => new PayerFlow(g.Key.UserId, g.Key.CategoryId, g.Sum(x => x.Cents)))
            .Where(f => f.Cents > 0)
            .OrderByDescending(f => f.Cents)
            .ToList();

    /// <summary>Categories and their largest descriptions; the rest of a category's descriptions fold into one leaf.</summary>
    public static IReadOnlyList<TreeBranch> Tree(IReadOnlyList<(ReportRow Row, long Cents)> inPeriod, string othersLabel) =>
        inPeriod.GroupBy(x => x.Row.CategoryId)
            .Select(g =>
            {
                var leaves = g.GroupBy(x => DescriptionKey.For(x.Row.Description))
                    .Select(d => (Description: d.OrderByDescending(x => x.Row.Date).First().Row.Description.Trim(), Cents: d.Sum(x => x.Cents)))
                    .OrderByDescending(d => d.Cents).ToList();
                var shown = leaves.Take(TreeLeaves).ToList();
                var rest = leaves.Skip(TreeLeaves).Sum(d => d.Cents);
                if (rest > 0) shown.Add((othersLabel, rest));
                return new TreeBranch(g.Key, g.Sum(x => x.Cents), shown);
            })
            .OrderByDescending(b => b.Cents)
            .ToList();

    /// <summary>The first day the balance chart needs expense rows for; earlier ones only add up to its opening balance.</summary>
    public static DateOnly BalanceStart(ReportPeriod period) =>
        ReportPeriod.Containing(ReportGranularity.Month, period.End.AddDays(-1)).Shift(1 - MonthsShown).Start;

    /// <summary>
    /// The viewer's household-wide position at the end of each of the 12 months up to the period: what they paid minus
    /// their share, plus settlements they paid minus settlements they received. Same rules as the ledger, summed over
    /// every live group, so the last point matches the balance shown on the Expenses home.
    /// <paramref name="rows"/> hold the expenses from some day on or before <see cref="BalanceStart"/>, and
    /// <paramref name="openingCents"/> is the viewer's net (paid minus share) from every expense before that day.
    /// </summary>
    public static IReadOnlyList<BalancePoint> Balance(
        IReadOnlyList<ReportRow> rows, long openingCents, IReadOnlyList<SettlementRow> settlements, ReportPeriod period,
        Guid viewerId)
    {
        var lastMonth = ReportPeriod.Containing(ReportGranularity.Month, period.End.AddDays(-1));
        return Enumerable.Range(0, MonthsShown).Select(i => lastMonth.Shift(i - MonthsShown + 1)).Select(m =>
        {
            var expenses = openingCents + rows.Where(r => r.Date < m.End).Sum(r =>
                r.FundingSources.Where(f => f.UserId == viewerId).Sum(f => f.Cents)
                - r.Allocations.Where(a => a.UserId == viewerId).Sum(a => a.Cents));
            var settled = settlements.Where(s => s.Date < m.End).Sum(s =>
                (s.PayerId == viewerId ? s.Cents : 0) - (s.RecipientId == viewerId ? s.Cents : 0));
            return new BalancePoint(m.Start, expenses + settled);
        }).ToList();
    }

    /// <summary>Cash the viewer paid and received per month; a household settle counts once, at its cash total.</summary>
    public static IReadOnlyList<SettlementMonth> Settlements(
        IReadOnlyList<SettlementRow> settlements, ReportPeriod period, Guid viewerId)
    {
        var cash = settlements
            .Where(s => s.HouseholdSettlementId is null || s.IsHouseholdLead)
            // Offsets come first, so a lead leg can be one: it runs recipient → payer, the other way from the cash.
            .Select(s => s.IsOffset
                ? (s.Date, PayerId: s.RecipientId, RecipientId: s.PayerId, Cents: s.HouseholdSettlementCents ?? s.Cents)
                : (s.Date, s.PayerId, s.RecipientId, Cents: s.HouseholdSettlementCents ?? s.Cents))
            .ToList();
        var lastMonth = ReportPeriod.Containing(ReportGranularity.Month, period.End.AddDays(-1));
        return Enumerable.Range(0, MonthsShown).Select(i => lastMonth.Shift(i - MonthsShown + 1)).Select(m =>
            new SettlementMonth(
                m.Start,
                cash.Where(c => m.Contains(c.Date) && c.PayerId == viewerId).Sum(c => c.Cents),
                cash.Where(c => m.Contains(c.Date) && c.RecipientId == viewerId).Sum(c => c.Cents)))
            .ToList();
    }
}
