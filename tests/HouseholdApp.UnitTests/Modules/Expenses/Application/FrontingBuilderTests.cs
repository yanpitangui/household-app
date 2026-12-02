using HouseholdApp.Application.Modules.Expenses.Application.Reports;
using HouseholdApp.Application.Modules.Expenses.Domain;

namespace HouseholdApp.UnitTests.Modules.Expenses.Application;

public sealed class FrontingBuilderTests
{
    private static readonly Guid Ana = Guid.NewGuid();
    private static readonly Guid Bia = Guid.NewGuid();
    private static readonly DateOnly RowsFrom = new(2026, 8, 1);
    private static ReportPeriod Month(string key) => ReportPeriod.Parse(ReportGranularity.Month, key)!;

    private static ReportRow Row(string date, string description, Guid payer, long cents, long anaShare) =>
        new(Guid.NewGuid(), description, DateOnly.Parse(date), cents, [new FundingSource(payer, cents)],
            [new Allocation(Ana, anaShare), new Allocation(Bia, cents - anaShare)], Guid.NewGuid(), null);

    // Bia pays the rent in her name every month, all of it Ana's; in November she also pays EDP for Ana and Ana
    // pays the market for both.
    private static readonly IReadOnlyList<ReportRow> Rows =
    [
        Row("2026-08-05", "Aluguel", Bia, 200000, 200000), Row("2026-09-05", "Aluguel", Bia, 200000, 200000),
        Row("2026-10-05", "Aluguel", Bia, 200000, 200000), Row("2026-11-05", "Aluguel", Bia, 200000, 200000),
        Row("2026-11-10", "EDP", Bia, 25000, 25000),
        Row("2026-11-12", "Mercado", Ana, 30000, 15000),
    ];

    private static readonly IReadOnlyList<SettlementRow> Settlements =
        [new(new DateOnly(2026, 10, 15), Ana, Bia, 600000, false, null, null, false)];

    private static FrontingPair Build(string month, string today) =>
        FrontingBuilder.Build(Rows, Settlements, Month(month), Ana, DateOnly.Parse(today), RowsFrom).Single();

    [Test]
    public async Task Each_side_lists_what_was_paid_beyond_its_share_and_marks_bills_that_repeat()
    {
        var f = Build("2026-11", "2026-11-20");

        await Assert.That(f.OtherId).IsEqualTo(Bia);
        await Assert.That(f.TheyFronted).IsEquivalentTo(
            [new FrontedLine("aluguel", "Aluguel", 200000, true), new FrontedLine("edp", "EDP", 25000, false)],
            TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(f.YouFronted.Single()).IsEqualTo(new FrontedLine("mercado", "Mercado", 15000, false));
        await Assert.That(f.YouOweCents).IsEqualTo(210000);
        await Assert.That(f.RepeatingCents).IsEqualTo(200000);
        await Assert.That(f.OtherCents).IsEqualTo(10000);
        await Assert.That(f.RepeatingMonthlyCents).IsEqualTo(200000);
    }

    [Test]
    public async Task The_month_in_progress_shows_the_last_settlement_and_what_built_up_since()
    {
        var current = Build("2026-11", "2026-11-20");
        var past = Build("2026-10", "2026-11-20");

        await Assert.That(current.Settled).IsEqualTo(new SettledSince(new DateOnly(2026, 10, 15), 36, 210000));
        await Assert.That(past.Settled).IsNull();
    }

    [Test]
    public async Task Never_settled_and_a_settlement_older_than_the_rows_read_have_no_amount_since()
    {
        var never = FrontingBuilder.Build(Rows, [], Month("2026-11"), Ana, new DateOnly(2026, 11, 20), RowsFrom).Single();
        var old = FrontingBuilder.Build(Rows, [new(new DateOnly(2026, 1, 10), Bia, Ana, 100, false, null, null, false)],
            Month("2026-11"), Ana, new DateOnly(2026, 11, 20), RowsFrom).Single();

        await Assert.That(never.Settled).IsEqualTo(new SettledSince(null, null, null));
        await Assert.That(old.Settled!.SinceCents).IsNull();
    }

    [Test]
    public async Task Small_descriptions_past_the_top_fold_into_others()
    {
        var rows = Enumerable.Range(1, 6).Select(i => Row("2026-11-0" + i, "Thing " + i, Bia, 1000 * i, 1000 * i)).ToList();

        var lines = FrontingBuilder.Build(rows, [], Month("2026-11"), Ana, new DateOnly(2026, 12, 5), RowsFrom).Single().TheyFronted;

        await Assert.That(lines.Count).IsEqualTo(FrontingBuilder.LinesShown + 1);
        await Assert.That(lines[^1].IsOthers).IsTrue();
        await Assert.That(lines[^1].Cents).IsEqualTo(1000 + 2000);
    }
}
