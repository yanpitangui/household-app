using HouseholdApp.Application.Modules.Expenses.Domain;

namespace HouseholdApp.Application.Modules.Expenses.Application.Reports;

/// <summary>
/// A description bought often enough to be a habit: how often, what it costs a year, when it was last bought.
/// DaysAgo is set only when the period is the one in progress.
/// </summary>
public sealed record Habit(decimal EveryDays, long YearlyCents, DateOnly Last, int? DaysAgo);

/// <summary>A description first bought in the period, never in the year before it.</summary>
public sealed record NewDescription(string Key, string Description, int Count, long Cents);

/// <summary>
/// Usual one-off spending per day of the month (index 0 is day 1). Peak is the 5-day stretch with the most of it;
/// PeakShare is its percentage of the month.
/// </summary>
public sealed record DayOfMonthSpend(IReadOnlyList<long> AverageCents, int Months, int PeakStart, int PeakShare)
{
    public int PeakEnd => PeakStart + HabitsBuilder.PeakDays - 1;
}

/// <summary>Days of the month in progress with no one-off spending, against the usual by the same day.</summary>
public sealed record NoSpendDays(int Days, int? UsualDays);

/// <summary>
/// Habits over one-off expenses only: recurring bills and installments are commitments, not habits. Pure, fed the
/// perspective's amounts by <see cref="InsightsBuilder"/>.
/// </summary>
public static class HabitsBuilder
{
    public const int HabitMonths = 6;
    public const int HabitMinCount = 4;
    public const int NewLookbackMonths = 12;
    public const int NewMinHistoryMonths = 3;
    public const int NewMinCount = 2;
    public const int NewShown = 3;
    public const int RhythmMonths = 12;
    public const int RhythmMinMonths = 3;
    public const int PeakDays = 5;

    private static IEnumerable<(ReportRow Row, long Cents)> OneOff(IEnumerable<(ReportRow Row, long Cents)> counted) =>
        counted.Where(x => x.Row.Kind == ExpenseKind.OneOff);

    /// <summary>The habit behind each description key with enough one-off purchases in the months up to the period end.</summary>
    public static IReadOnlyDictionary<string, Habit> Habits(
        IReadOnlyList<(ReportRow Row, long Cents)> counted, ReportPeriod period, DateOnly today)
    {
        var end = period.End < today.AddDays(1) ? period.End : today.AddDays(1);
        var start = end.AddMonths(-HabitMonths);
        var windowDays = end.DayNumber - start.DayNumber;
        return OneOff(counted)
            .Where(x => x.Row.Date >= start && x.Row.Date < end)
            .GroupBy(x => DescriptionKey.For(x.Row.Description))
            // Distinct days: four purchases in one afternoon are not a habit.
            .Where(g => g.Key.Length > 0 && g.Select(x => x.Row.Date).Distinct().Count() >= HabitMinCount)
            .ToDictionary(g => g.Key, g =>
            {
                var first = g.Min(x => x.Row.Date);
                var last = g.Max(x => x.Row.Date);
                return new Habit(
                    Math.Round((last.DayNumber - first.DayNumber) / (decimal)(g.Count() - 1), 1),
                    g.Sum(x => x.Cents) * 365 / windowDays,
                    last,
                    period.Contains(today) ? today.DayNumber - last.DayNumber : null);
            });
    }

    public static IReadOnlyList<NewDescription> NewDescriptions(
        IReadOnlyList<(ReportRow Row, long Cents)> counted, ReportPeriod period, DateOnly historyStart)
    {
        // With little history everything looks new.
        if (historyStart > period.Start.AddMonths(-NewMinHistoryMonths)) return [];
        var lookback = period.Start.AddMonths(-NewLookbackMonths);
        var seenBefore = OneOff(counted)
            .Where(x => x.Row.Date >= lookback && x.Row.Date < period.Start)
            .Select(x => DescriptionKey.For(x.Row.Description))
            .ToHashSet();
        return OneOff(counted)
            .Where(x => period.Contains(x.Row.Date))
            .GroupBy(x => DescriptionKey.For(x.Row.Description))
            .Where(g => g.Key.Length > 0 && !seenBefore.Contains(g.Key) && g.Count() >= NewMinCount
                && g.Sum(x => x.Cents) >= InsightsBuilder.NewCategoryMinCents)
            .Select(g => new NewDescription(
                g.Key, g.OrderByDescending(x => x.Row.Date).First().Row.Description.Trim(), g.Count(), g.Sum(x => x.Cents)))
            .OrderByDescending(n => n.Cents).ThenBy(n => n.Key)
            .Take(NewShown)
            .ToList();
    }

    public static DayOfMonthSpend? DayOfMonth(
        IReadOnlyList<(ReportRow Row, long Cents)> counted, ReportPeriod period, DateOnly today, DateOnly historyStart)
    {
        var currentMonth = new DateOnly(today.Year, today.Month, 1);
        var end = period.End < currentMonth ? period.End : currentMonth;
        end = new DateOnly(end.Year, end.Month, 1); // complete months only
        var firstFull = new DateOnly(historyStart.Year, historyStart.Month, 1);
        if (firstFull < historyStart) firstFull = firstFull.AddMonths(1);
        var months = Enumerable.Range(1, RhythmMonths)
            .Select(i => end.AddMonths(-i))
            .Where(m => m >= firstFull)
            .ToList();
        if (months.Count < RhythmMinMonths) return null;

        var from = months.Min();
        var sums = new long[31];
        foreach (var (row, cents) in OneOff(counted).Where(x => x.Row.Date >= from && x.Row.Date < end))
            sums[row.Date.Day - 1] += cents;
        var average = Enumerable.Range(1, 31)
            .Select(day => months.Count(m => DateTime.DaysInMonth(m.Year, m.Month) >= day) is var n and > 0 ? sums[day - 1] / n : 0)
            .ToList();

        var total = average.Sum();
        if (total == 0) return null;
        var peakStart = Enumerable.Range(1, 31 - PeakDays + 1)
            .MaxBy(s => average.Skip(s - 1).Take(PeakDays).Sum());
        var share = (int)Math.Round(average.Skip(peakStart - 1).Take(PeakDays).Sum() * 100m / total);
        return new DayOfMonthSpend(average, months.Count, peakStart, share);
    }

    public static NoSpendDays? NoSpend(
        IReadOnlyList<(ReportRow Row, long Cents)> counted, ReportPeriod period, DateOnly today, DateOnly historyStart)
    {
        if (period.Granularity != ReportGranularity.Month || !period.Contains(today)) return null;
        var elapsed = today.DayNumber - period.Start.DayNumber + 1;
        var spentDays = OneOff(counted).Select(x => x.Row.Date).ToHashSet();
        int Free(DateOnly start, int days) =>
            Enumerable.Range(0, Math.Min(days, DateTime.DaysInMonth(start.Year, start.Month)))
                .Count(d => !spentDays.Contains(start.AddDays(d)));

        var comparison = Enumerable.Range(1, InsightsBuilder.ComparisonPeriods)
            .Select(i => period.Shift(-i))
            // A month cut by the start of history would count its empty first days as no-spend.
            .Where(m => m.Start >= historyStart)
            .ToList();
        int? usual = comparison.Count == 0
            ? null
            : (int)Math.Round(comparison.Average(m => Free(m.Start, elapsed)));
        return new NoSpendDays(Free(period.Start, elapsed), usual);
    }
}
