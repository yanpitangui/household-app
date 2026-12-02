using HouseholdApp.Application.Modules.Expenses.Application.Reports;
using HouseholdApp.Application.Modules.Expenses.Domain;

namespace HouseholdApp.UnitTests.Modules.Expenses.Application;

public sealed class MoreInsightsTests
{
    private static readonly Guid Ana = Guid.NewGuid();
    private static readonly Guid Bia = Guid.NewGuid();
    private static readonly Guid Food = Guid.NewGuid();
    private static ReportPeriod Month(string key) => ReportPeriod.Parse(ReportGranularity.Month, key)!;

    // Paid by payer, split between Ana and Bia.
    private static ReportRow Row(string date, long anaShare, long biaShare, Guid? payer = null, string description = "x", Guid? category = null) =>
        new(Guid.NewGuid(), description, DateOnly.Parse(date), anaShare + biaShare,
            [new FundingSource(payer ?? Ana, anaShare + biaShare)],
            new[] { new Allocation(Ana, anaShare), new Allocation(Bia, biaShare) }.Where(a => a.Cents > 0).ToList(),
            Guid.NewGuid(), category);

    private static List<(ReportRow Row, long Cents)> Counted(params ReportRow[] rows) => rows.Select(r => (r, r.TotalCents)).ToList();

    [Test]
    public async Task Ytd_runs_to_today_and_compares_with_last_year_on_the_same_day()
    {
        var ytd = MoreInsights.Ytd(
            Counted(Row("2025-01-03", 100, 0), Row("2025-02-01", 400, 0), Row("2026-01-02", 300, 0)),
            Month("2026-01"), new DateOnly(2026, 1, 10));

        await Assert.That(ytd.Year).IsEqualTo(2026);
        await Assert.That(ytd.ThisYearCents).IsEqualTo(300);
        await Assert.That(ytd.DaysSoFar).IsEqualTo(10);
        await Assert.That(ytd.LastYearSameDayCents).IsEqualTo(100);
        await Assert.That(ytd.LastYear[^1]).IsEqualTo(500);
    }

    [Test]
    public async Task Price_trend_compares_earlier_and_recent_halves_of_a_repeated_description()
    {
        var trends = MoreInsights.PriceTrends(
            Counted(
                Row("2026-06-01", 20000, 0, description: "Mercado"), Row("2026-07-01", 20000, 0, description: "mercado"),
                Row("2026-10-01", 25000, 0, description: "Mercado"), Row("2026-11-01", 25000, 0, description: "Mercado"),
                Row("2026-11-02", 100, 0, description: "Padaria")),
            Month("2026-11"));

        await Assert.That(trends.Single().Description).IsEqualTo("Mercado");
        await Assert.That(trends[0].EarlierAverageCents).IsEqualTo(20000);
        await Assert.That(trends[0].RecentAverageCents).IsEqualTo(25000);
        await Assert.That(trends[0].Change).IsEqualTo(0.25m);
    }

    [Test]
    public async Task Flows_follow_each_funding_source_into_the_category()
    {
        var flows = MoreInsights.Flows(
            [Row("2026-11-01", 50, 50, Ana, category: Food), Row("2026-11-02", 30, 30, Bia, category: Food), Row("2026-11-03", 10, 0, Ana)],
            Month("2026-11"));

        await Assert.That(flows).Contains(new PayerFlow(Ana, Food, 100));
        await Assert.That(flows).Contains(new PayerFlow(Bia, Food, 60));
        await Assert.That(flows).Contains(new PayerFlow(Ana, null, 10));
    }

    [Test]
    public async Task Tree_folds_small_descriptions_into_one_leaf()
    {
        var rows = Enumerable.Range(0, MoreInsights.TreeLeaves + 2)
            .Select(i => Row("2026-11-01", 100 * (i + 1), 0, description: $"d{i}", category: Food)).ToArray();

        var tree = MoreInsights.Tree(Counted(rows), "…");

        await Assert.That(tree.Single().Leaves.Count).IsEqualTo(MoreInsights.TreeLeaves + 1);
        await Assert.That(tree[0].Leaves[^1]).IsEqualTo(("…", 100L + 200L));
    }

    [Test]
    public async Task Balance_adds_what_you_paid_minus_your_share_and_settlements()
    {
        IReadOnlyList<ReportRow> rows = [Row("2026-10-05", 500, 500, Ana), Row("2026-11-05", 300, 300, Bia)];
        IReadOnlyList<SettlementRow> settlements = [new(new DateOnly(2026, 11, 20), Bia, Ana, 200, false, null, null, false)];

        var points = MoreInsights.Balance(rows, 0, settlements, Month("2026-11"), Ana);

        await Assert.That(points.Count).IsEqualTo(12);
        await Assert.That(points[^2].Cents).IsEqualTo(500);           // October: Bia owes Ana her half
        await Assert.That(points[^1].Cents).IsEqualTo(500 - 300 - 200); // Ana owes Bia's half back, Bia paid 200
    }

    [Test]
    public async Task Balance_starts_every_month_from_the_opening_net_of_older_expenses()
    {
        IReadOnlyList<ReportRow> rows = [Row("2026-10-05", 500, 500, Ana)];

        var points = MoreInsights.Balance(rows, 700, [], Month("2026-11"), Ana);

        await Assert.That(points[0].Cents).IsEqualTo(700);
        await Assert.That(points[^1].Cents).IsEqualTo(700 + 500);
        await Assert.That(MoreInsights.BalanceStart(Month("2026-11"))).IsEqualTo(points[0].Month);
    }

    [Test]
    public async Task A_household_settle_counts_its_cash_once_even_when_its_lead_leg_is_an_offset()
    {
        var hs = Guid.NewGuid();
        IReadOnlyList<SettlementRow> legs =
        [
            // Lead leg is an offset: it runs recipient (Ana) → payer (Bia) and carries the 1000 cash total.
            new(new DateOnly(2026, 11, 3), Ana, Bia, 300, true, hs, 1000, true),
            new(new DateOnly(2026, 11, 3), Bia, Ana, 1300, false, hs, null, false),
            new(new DateOnly(2026, 11, 9), Ana, Bia, 50, false, null, null, false),
        ];

        var months = MoreInsights.Settlements(legs, Month("2026-11"), Bia);

        await Assert.That(months[^1]).IsEqualTo(new SettlementMonth(new DateOnly(2026, 11, 1), 1000, 50));
    }
}
