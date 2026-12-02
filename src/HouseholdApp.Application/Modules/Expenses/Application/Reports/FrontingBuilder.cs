using HouseholdApp.Application.Modules.Expenses.Domain;
using HouseholdApp.Application.Modules.Expenses.Infrastructure.Projections;

namespace HouseholdApp.Application.Modules.Expenses.Application.Reports;

/// <summary>
/// One description's part of what a member fronted: the money paid beyond their own share. Repeats is set when the
/// same description was fronted the same way in most recent months. An empty Key is the rest folded together.
/// </summary>
public sealed record FrontedLine(string Key, string Description, long Cents, bool Repeats)
{
    public bool IsOthers => Key.Length == 0;
}

/// <summary>When the viewer and the other member last settled, and what built up since. Last is null when never.</summary>
public sealed record SettledSince(DateOnly? Last, int? DaysAgo, long? SinceCents);

/// <summary>
/// What makes up the viewer's balance with one other member in the period. Every amount is signed from the viewer's
/// side: positive means the viewer owes the other member.
/// </summary>
public sealed record FrontingPair(
    Guid OtherId,
    IReadOnlyList<FrontedLine> TheyFronted,
    long TheyFrontedCents,
    IReadOnlyList<FrontedLine> YouFronted,
    long YouFrontedCents,
    long RepeatingCents,
    long RepeatingMonthlyCents,
    SettledSince? Settled)
{
    public long YouOweCents => TheyFrontedCents - YouFrontedCents;
    public long OtherCents => YouOweCents - RepeatingCents;
}

/// <summary>
/// Splits each expense between members the way the ledger does, then groups the viewer's side by description. Pure.
/// Settlements are left out of the period totals: this explains where the debt comes from, not what is left of it.
/// </summary>
public static class FrontingBuilder
{
    public const int RepeatMonths = 4;
    public const int RepeatMinMonths = 3;
    public const int LinesShown = 4;

    /// <param name="rows">Live expenses from <paramref name="rowsFrom"/> to the period end.</param>
    public static IReadOnlyList<FrontingPair> Build(
        IReadOnlyList<ReportRow> rows, IReadOnlyList<SettlementRow> settlements, ReportPeriod period, Guid viewerId,
        DateOnly today, DateOnly rowsFrom)
    {
        var legs = rows
            .SelectMany(r => LedgerMath.PairShares(LedgerMath.NetPerUser(r.FundingSources, r.Allocations))
                .Where(p => p.Debtor == viewerId || p.Creditor == viewerId)
                .Select(p => new Leg(
                    r.Date, DescriptionKey.For(r.Description), r.Description.Trim(),
                    p.Debtor == viewerId ? p.Creditor : p.Debtor,
                    p.Debtor == viewerId ? p.Cents : -p.Cents)))
            .ToList();

        var lastMonth = ReportPeriod.Containing(ReportGranularity.Month, period.End.AddDays(-1));
        var months = Enumerable.Range(0, RepeatMonths).Select(i => lastMonth.Shift(-i)).ToList();

        return legs.Select(l => l.Other).Distinct()
            .Select(other => Pair(other, legs.Where(l => l.Other == other).ToList(), settlements, period, months, viewerId, today, rowsFrom))
            .Where(p => p.TheyFrontedCents != 0 || p.YouFrontedCents != 0 || p.RepeatingMonthlyCents != 0)
            .OrderByDescending(p => Math.Abs(p.YouOweCents)).ThenBy(p => p.OtherId)
            .ToList();
    }

    private sealed record Leg(DateOnly Date, string Key, string Description, Guid Other, long Cents);

    private static FrontingPair Pair(
        Guid other, List<Leg> legs, IReadOnlyList<SettlementRow> settlements, ReportPeriod period,
        IReadOnlyList<ReportPeriod> months, Guid viewerId, DateOnly today, DateOnly rowsFrom)
    {
        // A description repeats one way when it was fronted that way in most of the recent months.
        var repeating = legs
            .Where(l => l.Key.Length > 0 && months.Any(m => m.Contains(l.Date)))
            .GroupBy(l => (l.Key, Sign: Math.Sign(l.Cents)))
            .Select(g => (g.Key, Present: months.Count(m => g.Any(l => m.Contains(l.Date))), Cents: g.Sum(l => l.Cents)))
            .Where(x => x.Present >= RepeatMinMonths)
            .ToList();
        var repeats = repeating.Select(x => x.Key).ToHashSet();
        bool Repeats(Leg l) => repeats.Contains((l.Key, Math.Sign(l.Cents)));

        var inPeriod = legs.Where(l => period.Contains(l.Date)).ToList();
        IReadOnlyList<FrontedLine> Lines(int sign)
        {
            var all = inPeriod.Where(l => Math.Sign(l.Cents) == sign)
                .GroupBy(l => l.Key)
                .Select(g => new FrontedLine(
                    g.Key, g.OrderByDescending(l => l.Date).First().Description, Math.Abs(g.Sum(l => l.Cents)),
                    g.Key.Length > 0 && repeats.Contains((g.Key, sign))))
                .OrderByDescending(l => l.Cents).ThenBy(l => l.Key)
                .ToList();
            var shown = all.Where(l => l.Key.Length > 0).Take(LinesShown).ToList();
            var rest = all.Sum(l => l.Cents) - shown.Sum(l => l.Cents);
            if (rest > 0) shown.Add(new FrontedLine("", "", rest, false));
            return shown;
        }

        SettledSince? settled = null;
        if (period.Contains(today))
        {
            var last = settlements
                .Where(s => (s.PayerId == viewerId && s.RecipientId == other) || (s.PayerId == other && s.RecipientId == viewerId))
                .Select(s => (DateOnly?)s.Date)
                .Max();
            // Expenses older than the rows read can't be summed, so an older settlement only gets its date.
            settled = new SettledSince(
                last, today.DayNumber - last?.DayNumber,
                last is { } d && d >= rowsFrom ? legs.Where(l => l.Date > d).Sum(l => l.Cents) : null);
        }

        var they = Lines(1);
        var you = Lines(-1);
        return new FrontingPair(
            other, they, they.Sum(l => l.Cents), you, you.Sum(l => l.Cents),
            inPeriod.Where(Repeats).Sum(l => l.Cents),
            repeating.Sum(x => x.Cents / x.Present),
            settled);
    }
}
