using HouseholdApp.Application.Modules.Expenses.Application.Reports;
using HouseholdApp.Application.Modules.Expenses.Domain;

namespace HouseholdApp.UnitTests.Modules.Expenses.Application;

public sealed class HabitsBuilderTests
{
    private static readonly Guid Ana = Guid.NewGuid();
    private static ReportPeriod Month(string key) => ReportPeriod.Parse(ReportGranularity.Month, key)!;

    private static ReportRow Row(string date, long cents, string description = "x", ExpenseKind kind = ExpenseKind.OneOff) =>
        new(Guid.NewGuid(), description, DateOnly.Parse(date), cents, [new FundingSource(Ana, cents)], [new Allocation(Ana, cents)],
            Guid.NewGuid(), null, kind);

    private static InsightsTotals Build(IReadOnlyList<ReportRow> rows, string month, string today) =>
        InsightsBuilder.Build(rows, Month(month), ReportPerspective.Household, Ana, DateOnly.Parse(today));

    [Test]
    public async Task A_description_bought_often_enough_is_a_habit_with_cadence_yearly_cost_and_last_purchase()
    {
        IReadOnlyList<ReportRow> rows =
        [
            Row("2026-11-01", 6000, "iFood"), Row("2026-11-04", 6000, "IFOOD"), Row("2026-11-07", 6000, "iFood"),
            Row("2026-11-10", 6000, "iFood"),
            Row("2026-11-02", 500, "Padaria"), Row("2026-11-03", 500, "Padaria"), Row("2026-11-05", 500, "Padaria"), // 3: not yet
            Row("2026-11-05", 9000, "Netflix", ExpenseKind.Recurring), Row("2026-10-05", 9000, "Netflix", ExpenseKind.Recurring),
            Row("2026-09-05", 9000, "Netflix", ExpenseKind.Recurring), Row("2026-08-05", 9000, "Netflix", ExpenseKind.Recurring),
        ];

        var top = Build(rows, "2026-11", "2026-11-12").TopDescriptions;
        var ifood = top.Single(t => t.Description == "iFood").Habit!;

        await Assert.That(ifood.EveryDays).IsEqualTo(3m);
        await Assert.That(ifood.Last).IsEqualTo(new DateOnly(2026, 11, 10));
        await Assert.That(ifood.DaysAgo).IsEqualTo(2);
        var windowDays = new DateOnly(2026, 11, 13).DayNumber - new DateOnly(2026, 5, 13).DayNumber;
        await Assert.That(ifood.YearlyCents).IsEqualTo(24000L * 365 / windowDays);
        await Assert.That(top.Single(t => t.Description == "Padaria").Habit).IsNull();
        await Assert.That(top.Single(t => t.Description == "Netflix").Habit).IsNull(); // recurring is not a habit
    }

    [Test]
    public async Task Purchases_on_the_same_day_are_not_a_habit()
    {
        IReadOnlyList<ReportRow> rows = [.. Enumerable.Range(0, 5).Select(_ => Row("2026-11-03", 1000, "Uber"))];

        await Assert.That(Build(rows, "2026-11", "2026-11-12").TopDescriptions.Single().Habit).IsNull();
    }

    [Test]
    public async Task A_past_period_shows_no_days_ago()
    {
        IReadOnlyList<ReportRow> rows = [.. Enumerable.Range(1, 4).Select(d => Row($"2026-10-0{d}", 1000, "Uber"))];

        var habit = Build(rows, "2026-10", "2026-11-12").TopDescriptions.Single().Habit!;

        await Assert.That(habit.DaysAgo).IsNull();
    }

    [Test]
    public async Task New_descriptions_were_not_bought_in_the_year_before()
    {
        IReadOnlyList<ReportRow> rows =
        [
            Row("2026-06-01", 100, "Old start of history"),
            Row("2026-11-02", 9000, "Smart Fit"), Row("2026-11-20", 9000, "smart fit"),
            Row("2026-11-03", 20000, "Mercado"), Row("2026-11-04", 20000, "Mercado"), Row("2026-09-01", 100, "Mercado"),
            Row("2026-11-05", 20000, "Once"),
        ];

        var news = Build(rows, "2026-11", "2026-11-25").NewDescriptions;

        await Assert.That(news.Count).IsEqualTo(1);
        await Assert.That(news[0]).IsEqualTo(new NewDescription("smart fit", "smart fit", 2, 18000));
    }

    [Test]
    public async Task With_little_history_nothing_is_called_new()
    {
        IReadOnlyList<ReportRow> rows = [Row("2026-11-02", 9000, "Smart Fit"), Row("2026-11-20", 9000, "Smart Fit")];

        await Assert.That(Build(rows, "2026-11", "2026-11-25").NewDescriptions.Count).IsEqualTo(0);
    }

    [Test]
    public async Task Day_of_month_averages_complete_months_and_finds_the_peak()
    {
        // Aug–Oct complete (history from Aug 1); November is in progress and left out.
        IReadOnlyList<ReportRow> rows =
        [
            Row("2026-08-01", 300), Row("2026-08-06", 3000), Row("2026-09-06", 3000), Row("2026-10-06", 3000),
            Row("2026-10-07", 1500), Row("2026-11-20", 99999),
            Row("2026-10-20", 99999, kind: ExpenseKind.Recurring),
        ];

        var rhythm = Build(rows, "2026-11", "2026-11-25").DayOfMonth!;

        await Assert.That(rhythm.Months).IsEqualTo(3);
        await Assert.That(rhythm.AverageCents[5]).IsEqualTo(3000);
        await Assert.That(rhythm.AverageCents[19]).IsEqualTo(0);
        await Assert.That(rhythm.PeakStart).IsLessThanOrEqualTo(6);
        await Assert.That(rhythm.PeakEnd).IsGreaterThanOrEqualTo(7);
        await Assert.That(rhythm.PeakShare).IsEqualTo((int)Math.Round((3000 + 500) * 100m / (100 + 3000 + 500)));
    }

    [Test]
    public async Task Day_of_month_needs_three_complete_months()
    {
        IReadOnlyList<ReportRow> rows = [Row("2026-09-06", 3000), Row("2026-10-06", 3000)];

        await Assert.That(Build(rows, "2026-11", "2026-11-25").DayOfMonth).IsNull();
    }

    [Test]
    public async Task No_spend_days_count_the_month_so_far_against_earlier_months()
    {
        IReadOnlyList<ReportRow> rows =
        [
            Row("2026-10-01", 100), Row("2026-10-02", 100), // October: 3 of its first 5 days free
            Row("2026-11-01", 100), // November: 4 of 5 free
            Row("2026-11-03", 100, kind: ExpenseKind.Recurring), // a bill does not break a no-spend day
        ];

        var free = Build(rows, "2026-11", "2026-11-05").NoSpend!;
        var past = Build(rows, "2026-10", "2026-11-05").NoSpend;

        await Assert.That(free).IsEqualTo(new NoSpendDays(4, 3));
        await Assert.That(past).IsNull();
    }
}
