using HouseholdApp.Application.Modules.Expenses.Domain;

namespace HouseholdApp.Application.Modules.Expenses.Application.Reports;

/// <summary>
/// The selected month's running total by day against the average month before it. Actual is null for days still
/// ahead; Average is the mean running total of the comparison months on the same day. Forecast is set for the month
/// in progress only: null before today, then today's total plus what is committed and the usual one-off spending.
/// </summary>
public sealed record PaceSeries(
    IReadOnlyList<long?> Actual, IReadOnlyList<long> Average, int ComparisonMonths, IReadOnlyList<long?>? Forecast = null)
{
    public long? ForecastCents => Forecast?[^1];
}

/// <summary>A category spending well above or below its usual; AverageCents is scaled to the part of the period elapsed.</summary>
public sealed record UnusualCategory(Guid CategoryId, long Cents, long AverageCents)
{
    public bool IsNew => AverageCents == 0;
    public long DeltaCents => Cents - AverageCents;
}

/// <summary>One series of the categories-over-time chart: a category, "no category" (null id) or the rest folded together.</summary>
public sealed record CategorySeriesKey(Guid? CategoryId, bool IsOthers = false);

public sealed record CategoriesOverTime(
    IReadOnlyList<ReportPeriod> Periods, IReadOnlyList<CategorySeriesKey> Series, IReadOnlyList<IReadOnlyList<long>> Cents);

/// <summary>A description of the period; <see cref="Habit"/> is set when its one-off purchases make a habit.</summary>
public sealed record TopDescription(string Key, string Description, int Count, long TotalCents, Habit? Habit = null)
{
    public long AverageCents => Count == 0 ? 0 : TotalCents / Count;
}

public sealed record DaySpend(DateOnly Date, long Cents);

/// <summary>Spending per weekday, Monday first.</summary>
public sealed record WeekdaySpend(DayOfWeek Day, long Cents, int Count);

public sealed record InsightsTotals(
    ReportPeriod Period,
    ReportPerspective Perspective,
    PaceSeries? Pace,
    IReadOnlyList<UnusualCategory> Unusual,
    CategoriesOverTime OverTime,
    IReadOnlyList<TopDescription> TopDescriptions,
    IReadOnlyList<DaySpend> Days,
    IReadOnlyList<WeekdaySpend> Weekdays,
    IReadOnlyList<NewDescription> NewDescriptions,
    DayOfMonthSpend? DayOfMonth,
    NoSpendDays? NoSpend);

/// <summary>Insights over the same rows reports use; pure, so the comparisons are tested without a database.</summary>
public static class InsightsBuilder
{
    public const int ComparisonPeriods = 6;
    public const int TopCategories = 7;
    public const int TopDescriptionCount = 10;
    // A category needs to move by at least this much, and by this share, to be called unusual.
    public const long UnusualMinCents = 5000;
    public const decimal UnusualMinShare = 0.25m;
    public const long NewCategoryMinCents = 10000;

    /// <param name="committed">
    /// What recurring templates and installment plans will create from today to the period's end; the forecast is
    /// built only when it is given.
    /// </param>
    public static InsightsTotals Build(
        IReadOnlyList<ReportRow> rows, ReportPeriod period, ReportPerspective perspective, Guid viewerId, DateOnly today,
        IReadOnlyList<CommittedItem>? committed = null)
    {
        var counted = rows
            .Select(r => (Row: r, Cents: ReportBuilder.Amount(r, perspective, viewerId)))
            .Where(x => x.Cents > 0)
            .ToList();
        // Periods before the first recorded expense would only drag averages toward zero.
        var historyStart = counted.Count == 0 ? period.Start : counted.Min(x => x.Row.Date);
        var inPeriod = counted.Where(x => period.Contains(x.Row.Date)).ToList();

        return new InsightsTotals(
            period, perspective,
            period.Granularity == ReportGranularity.Month
                ? Pace(counted, period, today, historyStart, committed,
                    i => perspective == ReportPerspective.Household ? i.TotalCents : i.ViewerShareCents)
                : null,
            Unusual(counted, period, today, historyStart),
            OverTime(counted, period),
            Top(inPeriod, HabitsBuilder.Habits(counted, period, today)),
            Days(inPeriod, period),
            Weekdays(inPeriod),
            HabitsBuilder.NewDescriptions(counted, period, historyStart),
            HabitsBuilder.DayOfMonth(counted, period, today, historyStart),
            HabitsBuilder.NoSpend(counted, period, today, historyStart));
    }

    private static PaceSeries Pace(
        List<(ReportRow Row, long Cents)> counted, ReportPeriod month, DateOnly today, DateOnly historyStart,
        IReadOnlyList<CommittedItem>? committed, Func<CommittedItem, long> pick)
    {
        var days = month.End.DayNumber - month.Start.DayNumber;
        long[] Running(ReportPeriod m, bool oneOffOnly = false)
        {
            var perDay = new long[days];
            foreach (var (row, cents) in counted.Where(x => m.Contains(x.Row.Date) && (!oneOffOnly || x.Row.Kind == ExpenseKind.OneOff)))
                // A longer comparison month's last days land on this month's last day.
                perDay[Math.Min(row.Date.DayNumber - m.Start.DayNumber, days - 1)] += cents;
            for (var d = 1; d < days; d++) perDay[d] += perDay[d - 1];
            return perDay;
        }
        List<long> Mean(IReadOnlyList<long[]> series) => Enumerable.Range(0, days)
            .Select(d => series.Count == 0 ? 0 : series.Sum(c => c[d]) / series.Count)
            .ToList();

        var comparisonMonths = Enumerable.Range(1, ComparisonPeriods)
            .Select(i => month.Shift(-i))
            .Where(m => m.End > historyStart)
            .ToList();
        var average = Mean(comparisonMonths.Select(m => Running(m)).ToList());

        var actual = Running(month);
        var lastDay = today < month.Start ? -1 : Math.Min(today.DayNumber - month.Start.DayNumber, days - 1);

        IReadOnlyList<long?>? forecast = null;
        if (committed is not null && month.Contains(today) && comparisonMonths.Count > 0)
        {
            // Recurring and installment spending is already in the committed items, so the usual pace adds one-offs only.
            var oneOff = Mean(comparisonMonths.Select(m => Running(m, oneOffOnly: true)).ToList());
            var ahead = new long[days];
            foreach (var item in committed.Where(i => i.Date >= today && month.Contains(i.Date)))
                ahead[item.Date.DayNumber - month.Start.DayNumber] += pick(item);
            for (var d = 1; d < days; d++) ahead[d] += ahead[d - 1];
            forecast = Enumerable.Range(0, days)
                .Select(d => d < lastDay ? (long?)null : actual[lastDay] + ahead[d] + oneOff[d] - oneOff[lastDay])
                .ToList();
        }

        return new PaceSeries(
            actual.Select((c, d) => d <= lastDay ? c : (long?)null).ToList(), average, comparisonMonths.Count, forecast);
    }

    private static IReadOnlyList<UnusualCategory> Unusual(
        List<(ReportRow Row, long Cents)> counted, ReportPeriod period, DateOnly today, DateOnly historyStart)
    {
        // A period in progress is compared with the same share of a usual one: day 10 of 30 against a third of it.
        var totalDays = period.End.DayNumber - period.Start.DayNumber;
        var elapsedDays = Math.Clamp(today.DayNumber - period.Start.DayNumber + 1, 0, totalDays);
        var fraction = today >= period.End ? 1m : elapsedDays / (decimal)totalDays;
        if (fraction == 0) return [];

        var previous = Enumerable.Range(1, ComparisonPeriods)
            .Select(i => period.Shift(-i))
            .Where(p => p.End > historyStart)
            .ToList();
        if (previous.Count == 0) return [];

        var categories = counted.Where(x => x.Row.CategoryId is not null).Select(x => x.Row.CategoryId!.Value).Distinct();
        var found = new List<UnusualCategory>();
        foreach (var id in categories)
        {
            var current = counted.Where(x => x.Row.CategoryId == id && period.Contains(x.Row.Date)).Sum(x => x.Cents);
            var usual = previous.Sum(p => counted.Where(x => x.Row.CategoryId == id && p.Contains(x.Row.Date)).Sum(x => x.Cents))
                / previous.Count;
            var expected = (long)(usual * fraction);
            var delta = current - expected;
            var isNew = usual == 0 && current >= NewCategoryMinCents;
            var moved = expected > 0 && Math.Abs(delta) >= UnusualMinCents && Math.Abs(delta) >= expected * UnusualMinShare;
            if (isNew || moved) found.Add(new UnusualCategory(id, current, expected));
        }
        return found.OrderByDescending(u => Math.Abs(u.DeltaCents)).Take(5).ToList();
    }

    private static CategoriesOverTime OverTime(List<(ReportRow Row, long Cents)> counted, ReportPeriod period)
    {
        var periods = period.Trend();
        var window = counted.Where(x => x.Row.Date >= periods[0].Start && x.Row.Date < period.End).ToList();
        var ranked = window.GroupBy(x => x.Row.CategoryId)
            .Select(g => (Id: g.Key, Cents: g.Sum(x => x.Cents)))
            .OrderByDescending(c => c.Cents).ThenBy(c => c.Id)
            .ToList();
        var top = ranked.Take(TopCategories).Select(c => c.Id).ToList();
        var series = top.Select(id => new CategorySeriesKey(id)).ToList();
        if (ranked.Count > TopCategories) series.Add(new CategorySeriesKey(null, IsOthers: true));

        var cents = periods.Select(p =>
        {
            var inP = window.Where(x => p.Contains(x.Row.Date)).ToList();
            return (IReadOnlyList<long>)series.Select(s => s.IsOthers
                    ? inP.Where(x => !top.Contains(x.Row.CategoryId)).Sum(x => x.Cents)
                    : inP.Where(x => x.Row.CategoryId == s.CategoryId).Sum(x => x.Cents))
                .ToList();
        }).ToList();
        return new CategoriesOverTime(periods, series, cents);
    }

    private static IReadOnlyList<TopDescription> Top(
        List<(ReportRow Row, long Cents)> inPeriod, IReadOnlyDictionary<string, Habit> habits) =>
        inPeriod.GroupBy(x => DescriptionKey.For(x.Row.Description))
            .Where(g => g.Key.Length > 0)
            .Select(g => new TopDescription(
                g.Key, g.OrderByDescending(x => x.Row.Date).First().Row.Description.Trim(), g.Count(), g.Sum(x => x.Cents),
                habits.GetValueOrDefault(g.Key)))
            .OrderByDescending(t => t.TotalCents).ThenBy(t => t.Key)
            .Take(TopDescriptionCount)
            .ToList();

    private static IReadOnlyList<DaySpend> Days(List<(ReportRow Row, long Cents)> inPeriod, ReportPeriod period)
    {
        var byDay = inPeriod.GroupBy(x => x.Row.Date).ToDictionary(g => g.Key, g => g.Sum(x => x.Cents));
        return Enumerable.Range(0, period.End.DayNumber - period.Start.DayNumber)
            .Select(i => period.Start.AddDays(i))
            .Select(d => new DaySpend(d, byDay.GetValueOrDefault(d)))
            .ToList();
    }

    private static IReadOnlyList<WeekdaySpend> Weekdays(List<(ReportRow Row, long Cents)> inPeriod)
    {
        DayOfWeek[] order = [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday];
        return order.Select(d =>
        {
            var on = inPeriod.Where(x => x.Row.Date.DayOfWeek == d).ToList();
            return new WeekdaySpend(d, on.Sum(x => x.Cents), on.Count);
        }).ToList();
    }
}
