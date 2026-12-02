using HouseholdApp.Application.Modules.Expenses.Application.Reports;
using HouseholdApp.Application.Modules.Expenses.Domain;

namespace HouseholdApp.UnitTests.Modules.Expenses.Application;

public sealed class KindHistoryBuilderTests
{
    private static readonly Guid Ana = Guid.NewGuid();
    private static readonly Guid Bia = Guid.NewGuid();
    private static readonly DateOnly Today = new(2026, 12, 2);

    // Bia pays; Ana's share is the given part.
    private static ReportRow Row(string date, long cents, long anaShare, ExpenseKind kind) =>
        new(Guid.NewGuid(), "x", DateOnly.Parse(date), cents, [new FundingSource(Bia, cents)],
            [new Allocation(Ana, anaShare), new Allocation(Bia, cents - anaShare)], Guid.NewGuid(), null, kind);

    private static readonly IReadOnlyList<ReportRow> Rows =
    [
        Row("2025-12-20", 9999, 9999, ExpenseKind.OneOff), // before the window
        Row("2026-01-05", 2000, 1000, ExpenseKind.Installment),
        Row("2026-12-01", 3000, 3000, ExpenseKind.Recurring),
        Row("2026-12-02", 1000, 0, ExpenseKind.OneOff),
    ];

    [Test]
    public async Task Twelve_months_end_with_the_current_one_and_split_by_kind()
    {
        var months = KindHistoryBuilder.Build(Rows, ReportPerspective.Household, Ana, Today);

        await Assert.That(months.Count).IsEqualTo(12);
        await Assert.That(months[0]).IsEqualTo(new KindMonth(new DateOnly(2026, 1, 1), 0, 0, 2000));
        await Assert.That(months[^1]).IsEqualTo(new KindMonth(new DateOnly(2026, 12, 1), 1000, 3000, 0));
        await Assert.That(months[^1].FixedPercent).IsEqualTo(75);
        await Assert.That(months[5].FixedPercent).IsNull();
    }

    [Test]
    public async Task Me_counts_only_my_share()
    {
        var months = KindHistoryBuilder.Build(Rows, ReportPerspective.Me, Ana, Today);

        await Assert.That(months[0].InstallmentCents).IsEqualTo(1000);
        await Assert.That(months[^1]).IsEqualTo(new KindMonth(new DateOnly(2026, 12, 1), 0, 3000, 0));
        await Assert.That(months[^1].FixedPercent).IsEqualTo(100);
    }
}
