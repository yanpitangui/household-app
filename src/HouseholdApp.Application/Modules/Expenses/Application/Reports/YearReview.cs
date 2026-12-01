using HouseholdApp.Application.Modules.Expenses.Domain;

namespace HouseholdApp.Application.Modules.Expenses.Application.Reports;

public sealed record YearExpense(Guid Id, string Description, DateOnly Date, long Cents);

public sealed record RepeatedExpense(string Description, int Count, long Cents);

/// <summary>
/// A year at a glance in one perspective. While the year is running, <see cref="LastYearCents"/> covers last year up to
/// the same day, so the comparison is like for like. Ids and amounts only: names are read when shown.
/// </summary>
public sealed record YearReview(
    int Year,
    DateOnly Today,
    ReportPerspective Perspective,
    long TotalCents,
    int Count,
    long LastYearCents,
    IReadOnlyList<long> Months,
    IReadOnlyList<Slice> Categories,
    YearExpense? Biggest,
    RepeatedExpense? MostRepeated,
    IReadOnlyList<TypeSlice> ByType,
    IReadOnlyList<MemberSpend> Members,
    int SettlementCount,
    long SettlementCents,
    WeekdaySpend? BusiestWeekday)
{
    public bool InProgress => Today.Year == Year;
    public bool IsEmpty => Count == 0;
    public long AverageCents => Count == 0 ? 0 : TotalCents / Count;
    public int TopMonth => Months.Count == 0 ? 0 : Months.Select((c, i) => (c, i)).MaxBy(x => x.c).i;
    public decimal? Change => LastYearCents == 0 ? null : (TotalCents - LastYearCents) / (decimal)LastYearCents;
}

public static class YearReviewBuilder
{
    public const int TopCategories = 5;

    /// <param name="rows">The year and the one before it.</param>
    public static YearReview Build(
        IReadOnlyList<ReportRow> rows, IReadOnlyList<SettlementRow> settlements, int year, ReportPerspective perspective,
        Guid viewerId, DateOnly today)
    {
        var period = ReportPeriod.Containing(ReportGranularity.Year, new DateOnly(year, 1, 1));
        var totals = ReportBuilder.Build(rows, period, perspective, viewerId, today);
        var counted = rows
            .Select(r => (Row: r, Cents: ReportBuilder.Amount(r, perspective, viewerId)))
            .Where(x => x.Cents > 0)
            .ToList();
        var inYear = counted.Where(x => x.Row.Date.Year == year).ToList();

        // A running year compares with last year up to the same day; a finished one with all of last year.
        var lastYearThrough = today.Year == year ? today.AddYears(-1) : new DateOnly(year - 1, 12, 31);
        var lastYear = counted.Where(x => x.Row.Date.Year == year - 1 && x.Row.Date <= lastYearThrough).Sum(x => x.Cents);

        var months = Enumerable.Range(1, 12)
            .Select(m => inYear.Where(x => x.Row.Date.Month == m).Sum(x => x.Cents))
            .ToList();

        var biggest = inYear.OrderByDescending(x => x.Cents).ThenBy(x => x.Row.Date).Select(x =>
            new YearExpense(x.Row.Id, x.Row.Description.Trim(), x.Row.Date, x.Cents)).FirstOrDefault();

        var repeated = inYear.GroupBy(x => DescriptionKey.For(x.Row.Description))
            .Where(g => g.Key.Length > 0 && g.Count() > 1)
            .Select(g => new RepeatedExpense(
                g.OrderByDescending(x => x.Row.Date).First().Row.Description.Trim(), g.Count(), g.Sum(x => x.Cents)))
            .OrderByDescending(r => r.Count).ThenByDescending(r => r.Cents).ThenBy(r => r.Description)
            .FirstOrDefault();

        var busiest = inYear.GroupBy(x => x.Row.Date.DayOfWeek)
            .Select(g => new WeekdaySpend(g.Key, g.Sum(x => x.Cents), g.Count()))
            .OrderByDescending(w => w.Cents).ThenBy(w => w.Day)
            .FirstOrDefault();

        // A household settle counts once, at its cash total, through its lead leg.
        var cash = settlements
            .Where(s => s.Date.Year == year && (s.HouseholdSettlementId is null || s.IsHouseholdLead))
            .Where(s => perspective == ReportPerspective.Household || s.PayerId == viewerId || s.RecipientId == viewerId)
            .ToList();

        return new YearReview(
            year, today, perspective, totals.TotalCents, totals.Count, lastYear, months,
            totals.ByCategory.Take(TopCategories).ToList(), biggest, repeated, totals.ByType, totals.Members,
            cash.Count, cash.Sum(s => s.HouseholdSettlementCents ?? s.Cents), busiest);
    }
}
