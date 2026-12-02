using HouseholdApp.Application.Modules.Expenses.Application.Reports;
using HouseholdApp.Application.Modules.Expenses.Domain;

namespace HouseholdApp.UnitTests.Modules.Expenses.Application;

public sealed class InsightsBuilderTests
{
    private static readonly Guid Ana = Guid.NewGuid();
    private static readonly Guid Food = Guid.NewGuid();
    private static readonly Guid Fun = Guid.NewGuid();
    private static ReportPeriod Month(string key) => ReportPeriod.Parse(ReportGranularity.Month, key)!;

    private static ReportRow Row(
        string date, long cents, Guid? category = null, string description = "x", ExpenseKind kind = ExpenseKind.OneOff) =>
        new(Guid.NewGuid(), description, DateOnly.Parse(date), cents, [new FundingSource(Ana, cents)], [new Allocation(Ana, cents)],
            Guid.NewGuid(), category, kind);

    private static CommittedItem Committed(string date, ExpenseKind kind, long total, long share) =>
        new(DateOnly.Parse(date), kind, Guid.NewGuid(), "c", total, share);

    // October and November each: one-offs of 1000 (day 5) and 2000 (day 25), and a recurring 5000 on day 10.
    private static readonly IReadOnlyList<ReportRow> ForecastHistory =
    [
        Row("2026-10-05", 1000), Row("2026-10-25", 2000), Row("2026-10-10", 5000, kind: ExpenseKind.Recurring),
        Row("2026-11-05", 1000), Row("2026-11-25", 2000), Row("2026-11-10", 5000, kind: ExpenseKind.Recurring),
        Row("2026-12-02", 500),
    ];

    private static readonly IReadOnlyList<CommittedItem> DecemberCommitted =
    [
        Committed("2026-12-15", ExpenseKind.Recurring, 5000, 2500),
        Committed("2026-12-10", ExpenseKind.Installment, 1000, 500), // overdue, pinned to today
        Committed("2027-01-15", ExpenseKind.Recurring, 5000, 2500), // next month: never counted
    ];

    [Test]
    public async Task Forecast_adds_what_is_committed_and_the_usual_one_offs_still_ahead()
    {
        var pace = InsightsBuilder.Build(ForecastHistory, Month("2026-12"), ReportPerspective.Household, Ana,
            new DateOnly(2026, 12, 10), DecemberCommitted).Pace!;

        // 500 so far + 5000 + 1000 committed + 2000 of usual one-offs after day 10 (recurring left out of the usual).
        await Assert.That(pace.ForecastCents).IsEqualTo(8500);
        await Assert.That(pace.Forecast![8]).IsNull();
        await Assert.That(pace.Forecast[9]).IsEqualTo(1500); // today: actual plus the installment due today
        await Assert.That(pace.Forecast[14]).IsEqualTo(6500);
    }

    [Test]
    public async Task Forecast_for_me_counts_my_share_of_what_is_committed()
    {
        var pace = InsightsBuilder.Build(ForecastHistory, Month("2026-12"), ReportPerspective.Me, Ana,
            new DateOnly(2026, 12, 10), DecemberCommitted).Pace!;

        await Assert.That(pace.ForecastCents).IsEqualTo(500 + 2500 + 500 + 2000);
    }

    [Test]
    public async Task Forecast_is_only_for_the_month_in_progress_with_history()
    {
        var past = InsightsBuilder.Build(ForecastHistory, Month("2026-11"), ReportPerspective.Household, Ana,
            new DateOnly(2026, 12, 10), DecemberCommitted).Pace!;
        var noHistory = InsightsBuilder.Build([Row("2026-12-02", 500)], Month("2026-12"), ReportPerspective.Household, Ana,
            new DateOnly(2026, 12, 10), DecemberCommitted).Pace!;
        var notAsked = Build(ForecastHistory, "2026-12", "2026-12-10").Pace!;

        await Assert.That(past.Forecast).IsNull();
        await Assert.That(noHistory.Forecast).IsNull();
        await Assert.That(notAsked.Forecast).IsNull();
    }

    private static InsightsTotals Build(IReadOnlyList<ReportRow> rows, string month, string today) =>
        InsightsBuilder.Build(rows, Month(month), ReportPerspective.Household, Ana, DateOnly.Parse(today));

    [Test]
    public async Task Pace_runs_up_to_today_and_compares_with_earlier_months_on_the_same_day()
    {
        IReadOnlyList<ReportRow> rows =
        [
            Row("2026-10-01", 1000), Row("2026-10-15", 1000),
            Row("2026-11-01", 3000),
            Row("2026-12-02", 500),
        ];

        var pace = Build(rows, "2026-12", "2026-12-10").Pace!;

        await Assert.That(pace.ComparisonMonths).IsEqualTo(2); // nothing before October
        await Assert.That(pace.Actual[9]).IsEqualTo(500);
        await Assert.That(pace.Actual[10]).IsNull();
        await Assert.That(pace.Average[0]).IsEqualTo((1000 + 3000) / 2);
        await Assert.That(pace.Average[30]).IsEqualTo((2000 + 3000) / 2);
    }

    [Test]
    public async Task Pace_is_only_for_months()
    {
        var q = InsightsBuilder.Build([Row("2026-11-01", 100)], ReportPeriod.Parse(ReportGranularity.Quarter, "2026-Q4")!,
            ReportPerspective.Household, Ana, new DateOnly(2026, 12, 10));
        await Assert.That(q.Pace).IsNull();
    }

    [Test]
    public async Task A_category_well_above_its_average_is_unusual_and_a_steady_one_is_not()
    {
        IReadOnlyList<ReportRow> rows =
        [
            Row("2026-09-05", 20000, Food), Row("2026-10-05", 20000, Food), Row("2026-11-05", 32000, Food),
            Row("2026-09-05", 10000, Fun), Row("2026-10-05", 10000, Fun), Row("2026-11-05", 10500, Fun),
        ];

        var unusual = Build(rows, "2026-11", "2026-12-10").Unusual;

        await Assert.That(unusual.Count).IsEqualTo(1);
        await Assert.That(unusual[0].CategoryId).IsEqualTo(Food);
        await Assert.That(unusual[0].AverageCents).IsEqualTo(20000);
    }

    [Test]
    public async Task A_month_in_progress_is_compared_with_the_same_share_of_a_usual_month()
    {
        // Day 10 of 30: 10000 so far against a usual 30000 a month is right on pace.
        IReadOnlyList<ReportRow> rows = [Row("2026-10-05", 30000, Food), Row("2026-11-03", 10000, Food)];

        var unusual = Build(rows, "2026-11", "2026-11-10").Unusual;

        await Assert.That(unusual.Count).IsEqualTo(0);
    }

    [Test]
    public async Task Categories_past_the_top_fold_into_others()
    {
        var rows = Enumerable.Range(0, 9)
            .Select(i => Row("2026-11-05", 1000 * (i + 1), Guid.NewGuid()))
            .ToList();

        var overTime = Build(rows, "2026-11", "2026-12-10").OverTime;

        await Assert.That(overTime.Series.Count).IsEqualTo(InsightsBuilder.TopCategories + 1);
        await Assert.That(overTime.Series[^1].IsOthers).IsTrue();
        await Assert.That(overTime.Cents[^1][^1]).IsEqualTo(1000 + 2000);
    }

    [Test]
    public async Task Top_descriptions_merge_spellings_and_rank_by_total()
    {
        IReadOnlyList<ReportRow> rows =
        [
            Row("2026-11-01", 4000, description: "iFood"), Row("2026-11-02", 3500, description: "IFOOD!"),
            Row("2026-11-03", 9000, description: "Mercado"),
        ];

        var top = Build(rows, "2026-11", "2026-12-10").TopDescriptions;

        await Assert.That(top[0].Description).IsEqualTo("Mercado");
        await Assert.That(top[1].Count).IsEqualTo(2);
        await Assert.That(top[1].TotalCents).IsEqualTo(7500);
        await Assert.That(top[1].AverageCents).IsEqualTo(3750);
    }

    [Test]
    public async Task Days_cover_the_whole_period_and_weekdays_start_on_monday()
    {
        IReadOnlyList<ReportRow> rows = [Row("2026-11-02", 700)]; // a Monday

        var insights = Build(rows, "2026-11", "2026-12-10");

        await Assert.That(insights.Days.Count).IsEqualTo(30);
        await Assert.That(insights.Weekdays[0]).IsEqualTo(new WeekdaySpend(DayOfWeek.Monday, 700, 1));
    }
}
