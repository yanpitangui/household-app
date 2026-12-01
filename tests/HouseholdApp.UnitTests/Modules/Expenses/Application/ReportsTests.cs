using HouseholdApp.Application.Modules.Expenses.Application.Reports;
using HouseholdApp.Application.Modules.Expenses.Domain;

namespace HouseholdApp.UnitTests.Modules.Expenses.Application;

public sealed class ReportPeriodTests
{
    [Test]
    [Arguments(ReportGranularity.Month, "2026-11-17", "2026-11-01", "2026-12-01")]
    [Arguments(ReportGranularity.Quarter, "2026-11-17", "2026-10-01", "2027-01-01")]
    [Arguments(ReportGranularity.Quarter, "2026-03-31", "2026-01-01", "2026-04-01")]
    [Arguments(ReportGranularity.Year, "2026-11-17", "2026-01-01", "2027-01-01")]
    public async Task Containing_snaps_to_the_period_start(ReportGranularity g, string date, string start, string end)
    {
        var p = ReportPeriod.Containing(g, DateOnly.Parse(date));
        await Assert.That(p.Start).IsEqualTo(DateOnly.Parse(start));
        await Assert.That(p.End).IsEqualTo(DateOnly.Parse(end));
    }

    [Test]
    [Arguments(ReportGranularity.Month, "2026-11")]
    [Arguments(ReportGranularity.Quarter, "2026-Q4")]
    [Arguments(ReportGranularity.Year, "2026")]
    public async Task Keys_round_trip(ReportGranularity g, string key)
    {
        await Assert.That(ReportPeriod.Parse(g, key)!.Key).IsEqualTo(key);
    }

    [Test]
    [Arguments(ReportGranularity.Month, "2026-13")]
    [Arguments(ReportGranularity.Quarter, "2026-Q5")]
    [Arguments(ReportGranularity.Year, "-1")]
    [Arguments(ReportGranularity.Month, "nonsense")]
    public async Task Bad_keys_parse_to_null(ReportGranularity g, string key)
    {
        await Assert.That(ReportPeriod.Parse(g, key)).IsNull();
    }

    [Test]
    public async Task Previous_crosses_the_year_and_same_last_year_keeps_the_month()
    {
        var jan = ReportPeriod.Parse(ReportGranularity.Month, "2026-01")!;
        await Assert.That(jan.Previous.Key).IsEqualTo("2025-12");
        await Assert.That(jan.SameLastYear.Key).IsEqualTo("2025-01");
        await Assert.That(ReportPeriod.Parse(ReportGranularity.Quarter, "2026-Q1")!.Previous.Key).IsEqualTo("2025-Q4");
    }

    [Test]
    public async Task Trend_ends_with_the_period_oldest_first()
    {
        var trend = ReportPeriod.Parse(ReportGranularity.Month, "2026-11")!.Trend();
        await Assert.That(trend.Count).IsEqualTo(12);
        await Assert.That(trend[0].Key).IsEqualTo("2025-12");
        await Assert.That(trend[^1].Key).IsEqualTo("2026-11");
        await Assert.That(ReportPeriod.Parse(ReportGranularity.Year, "2026")!.Trend()[0].Key).IsEqualTo("2022");
    }

    [Test]
    public async Task Months_elapsed_counts_started_months_only()
    {
        var q4 = ReportPeriod.Parse(ReportGranularity.Quarter, "2026-Q4")!;
        await Assert.That(q4.MonthsElapsed(new DateOnly(2026, 11, 3))).IsEqualTo(2);
        await Assert.That(q4.MonthsElapsed(new DateOnly(2027, 2, 1))).IsEqualTo(3);
        await Assert.That(q4.MonthsElapsed(new DateOnly(2026, 9, 30))).IsEqualTo(0);
    }
}

public sealed class ReportBuilderTests
{
    private static readonly Guid Ana = Guid.NewGuid();
    private static readonly Guid Bia = Guid.NewGuid();
    private static readonly Guid Home = Guid.NewGuid();
    private static readonly Guid Trip = Guid.NewGuid();
    private static readonly Guid Groceries = Guid.NewGuid();
    private static readonly DateOnly Today = new(2026, 11, 20);

    // Ana pays; the cost splits as given.
    private static ReportRow Row(string date, long anaShare, long biaShare, Guid? group = null, Guid? category = null) =>
        new(Guid.NewGuid(), "x", DateOnly.Parse(date), anaShare + biaShare,
            [new FundingSource(Ana, anaShare + biaShare)],
            new[] { new Allocation(Ana, anaShare), new Allocation(Bia, biaShare) }.Where(a => a.Cents > 0).ToList(),
            group ?? Home, category);

    private static ReportPeriod Nov => ReportPeriod.Parse(ReportGranularity.Month, "2026-11")!;

    [Test]
    public async Task Household_counts_full_cost_and_me_counts_my_share()
    {
        IReadOnlyList<ReportRow> rows = [Row("2026-11-02", 600, 400), Row("2026-11-10", 0, 500)];

        var household = ReportBuilder.Build(rows, Nov, ReportPerspective.Household, Ana, Today);
        var me = ReportBuilder.Build(rows, Nov, ReportPerspective.Me, Ana, Today);

        await Assert.That(household.TotalCents).IsEqualTo(1500);
        await Assert.That(household.Count).IsEqualTo(2);
        await Assert.That(me.TotalCents).IsEqualTo(600);
        await Assert.That(me.Count).IsEqualTo(1); // Bia's own expense isn't part of Ana's spending.
    }

    [Test]
    public async Task Previous_and_same_last_year_totals_come_from_their_periods()
    {
        IReadOnlyList<ReportRow> rows = [Row("2026-11-02", 100, 100), Row("2026-10-30", 50, 50), Row("2025-11-15", 300, 0), Row("2026-12-01", 999, 0)];

        var report = ReportBuilder.Build(rows, Nov, ReportPerspective.Household, Ana, Today);

        await Assert.That(report.TotalCents).IsEqualTo(200);
        await Assert.That(report.PreviousCents).IsEqualTo(100);
        await Assert.That(report.SameLastYearCents).IsEqualTo(300);
        await Assert.That(report.Trend[^1].Cents).IsEqualTo(200);
        await Assert.That(report.Trend[^1].PriorYearCents).IsEqualTo(300);
    }

    [Test]
    public async Task Breakdowns_put_the_largest_first_and_keep_uncategorized_as_its_own_row()
    {
        IReadOnlyList<ReportRow> rows =
        [
            Row("2026-11-02", 100, 0, category: Groceries),
            Row("2026-11-03", 400, 0),
            Row("2026-11-04", 50, 0, group: Trip, category: Groceries),
        ];

        var report = ReportBuilder.Build(rows, Nov, ReportPerspective.Household, Ana, Today);

        await Assert.That(report.ByCategory[0]).IsEqualTo(new Slice(null, 400, 1));
        await Assert.That(report.ByCategory[1]).IsEqualTo(new Slice(Groceries, 150, 2));
        await Assert.That(report.ByGroup[0]).IsEqualTo(new Slice(Home, 500, 2));
    }

    [Test]
    public async Task Members_show_paid_and_share_for_the_whole_household_in_either_perspective()
    {
        IReadOnlyList<ReportRow> rows = [Row("2026-11-02", 600, 400)];

        var me = ReportBuilder.Build(rows, Nov, ReportPerspective.Me, Bia, Today);

        await Assert.That(me.Members.Single(m => m.UserId == Ana)).IsEqualTo(new MemberSpend(Ana, 1000, 600));
        await Assert.That(me.Members.Single(m => m.UserId == Bia)).IsEqualTo(new MemberSpend(Bia, 0, 400));
    }

    [Test]
    public async Task Quarter_average_divides_by_months_started()
    {
        var q4 = ReportPeriod.Parse(ReportGranularity.Quarter, "2026-Q4")!;
        IReadOnlyList<ReportRow> rows = [Row("2026-10-02", 1000, 0), Row("2026-11-02", 2000, 0)];

        var report = ReportBuilder.Build(rows, q4, ReportPerspective.Household, Ana, Today);

        await Assert.That(report.MonthlyAverageCents).IsEqualTo(1500);
        await Assert.That(ReportBuilder.Build(rows, Nov, ReportPerspective.Household, Ana, Today).MonthlyAverageCents).IsNull();
    }
}
