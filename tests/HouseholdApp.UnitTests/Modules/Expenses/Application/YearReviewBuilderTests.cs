using HouseholdApp.Application.Modules.Expenses.Application.Reports;
using HouseholdApp.Application.Modules.Expenses.Domain;

namespace HouseholdApp.UnitTests.Modules.Expenses.Application;

public sealed class YearReviewBuilderTests
{
    private static readonly Guid Ana = Guid.NewGuid();
    private static readonly Guid Bia = Guid.NewGuid();

    private static ReportRow Row(string date, long anaShare, long biaShare, string description = "x", Guid? payer = null,
        ExpenseKind kind = ExpenseKind.OneOff) =>
        new(Guid.NewGuid(), description, DateOnly.Parse(date), anaShare + biaShare, [new FundingSource(payer ?? Ana, anaShare + biaShare)],
            new[] { new Allocation(Ana, anaShare), new Allocation(Bia, biaShare) }.Where(a => a.Cents > 0).ToList(),
            Guid.NewGuid(), null, kind);

    private static YearReview Build(IReadOnlyList<ReportRow> rows, string today, ReportPerspective perspective = ReportPerspective.Household,
        IReadOnlyList<SettlementRow>? settlements = null) =>
        YearReviewBuilder.Build(rows, settlements ?? [], 2026, perspective, Ana, DateOnly.Parse(today));

    [Test]
    public async Task A_running_year_compares_with_last_year_up_to_the_same_day()
    {
        var review = Build(
        [
            Row("2025-03-01", 1000, 0), Row("2025-11-01", 9000, 0),
            Row("2026-02-01", 1500, 0), Row("2026-03-05", 500, 0),
        ], "2026-06-30");

        await Assert.That(review.InProgress).IsTrue();
        await Assert.That(review.TotalCents).IsEqualTo(2000);
        await Assert.That(review.LastYearCents).IsEqualTo(1000);
        await Assert.That(review.Change).IsEqualTo(1m);
        await Assert.That(review.TopMonth).IsEqualTo(1); // February
    }

    [Test]
    public async Task A_finished_year_compares_with_all_of_last_year()
    {
        var review = Build([Row("2025-03-01", 1000, 0), Row("2025-11-01", 1000, 0), Row("2026-02-01", 3000, 0)], "2027-01-10");
        await Assert.That(review.LastYearCents).IsEqualTo(2000);
    }

    [Test]
    public async Task Highlights_pick_the_biggest_the_most_repeated_and_the_busiest_weekday()
    {
        var review = Build(
        [
            Row("2026-05-04", 3000, 0, "iFood"), Row("2026-05-11", 3000, 0, "IFOOD"), Row("2026-05-18", 3000, 0, "ifood!"),
            Row("2026-05-06", 20000, 0, "Geladeira"),
        ], "2026-12-01");

        await Assert.That(review.Biggest!.Description).IsEqualTo("Geladeira");
        await Assert.That(review.MostRepeated).IsEqualTo(new RepeatedExpense("ifood!", 3, 9000));
        await Assert.That(review.BusiestWeekday!.Day).IsEqualTo(DayOfWeek.Wednesday); // the fridge
    }

    [Test]
    public async Task Me_counts_only_my_share_and_settlements_count_a_household_settle_once()
    {
        var hs = Guid.NewGuid();
        IReadOnlyList<SettlementRow> settlements =
        [
            new(new DateOnly(2026, 4, 1), Bia, Ana, 300, false, hs, 1000, true),
            new(new DateOnly(2026, 4, 1), Bia, Ana, 700, false, hs, null, false),
            new(new DateOnly(2025, 4, 1), Bia, Ana, 50, false, null, null, false),
        ];
        var review = Build([Row("2026-02-01", 600, 400, payer: Bia)], "2026-12-01", ReportPerspective.Me, settlements);

        await Assert.That(review.TotalCents).IsEqualTo(600);
        await Assert.That(review.SettlementCount).IsEqualTo(1);
        await Assert.That(review.SettlementCents).IsEqualTo(1000);
    }
}
