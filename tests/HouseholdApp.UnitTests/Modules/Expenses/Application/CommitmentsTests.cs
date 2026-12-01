using HouseholdApp.Application.Modules.Expenses.Application.Reports;
using HouseholdApp.Application.Modules.Expenses.Domain;
using HouseholdApp.Application.Modules.Expenses.Infrastructure.Projections;
using HouseholdApp.Application.Shared.Domain;

namespace HouseholdApp.UnitTests.Modules.Expenses.Application;

public sealed class CommitmentProjectorTests
{
    private static readonly Guid Ana = Guid.NewGuid();
    private static readonly Guid Bia = Guid.NewGuid();
    private static readonly DateOnly Today = new(2026, 12, 1);
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Until = new(2027, 12, 1);

    // 3 installments of R$ 100 from 10 Nov: #1 was created, #2 (10 Dec) and #3 (10 Jan) are ahead.
    private static InstallmentPlanDocument Plan() => new()
    {
        Id = Guid.NewGuid(), Description = "Sofá", PayerId = Ana, TotalCents = 30000, Count = 3,
        PurchaseDate = new DateOnly(2026, 11, 10), FirstDate = new DateOnly(2026, 11, 10),
        Segments = [new SplitSegment(1, [new Allocation(Ana, 15000), new Allocation(Bia, 15000)])],
        Status = InstallmentPlanStatus.Active,
    };

    private static CommitmentTemplate Monthly(string description, DateOnly first, long cents) =>
        new(Guid.NewGuid(), description, new RecurrenceSchedule(RecurrenceFrequency.Monthly, first, new TimeOnly(12, 0)),
            cents, [new Allocation(Ana, cents / 2), new Allocation(Bia, cents - cents / 2)]);

    [Test]
    public async Task Installments_not_yet_created_land_on_their_due_dates()
    {
        var items = CommitmentProjector.Project([(Plan(), new HashSet<int> { 1 })], [], Now, Today, Until, TimeZoneInfo.Utc, Ana);

        await Assert.That(items.Select(i => i.Date)).IsEquivalentTo(
            [new DateOnly(2026, 12, 10), new DateOnly(2027, 1, 10)], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(items.All(i => i.Kind == ExpenseKind.Installment && i.TotalCents == 10000 && i.ViewerShareCents == 5000)).IsTrue();
    }

    [Test]
    public async Task An_overdue_installment_not_swept_yet_counts_today()
    {
        var plan = Plan();
        var items = CommitmentProjector.Project([(plan, new HashSet<int>())], [], Now, Today, Until, TimeZoneInfo.Utc, Ana);
        await Assert.That(items[0].Date).IsEqualTo(Today);
    }

    [Test]
    public async Task A_monthly_template_on_the_31st_falls_on_short_months_last_day()
    {
        var items = CommitmentProjector.Project([], [Monthly("Aluguel", new DateOnly(2026, 10, 31), 250000)],
            Now, Today, new DateOnly(2027, 3, 1), TimeZoneInfo.Utc, Ana);

        await Assert.That(items.Select(i => i.Date)).IsEquivalentTo(
            [new DateOnly(2026, 12, 31), new DateOnly(2027, 1, 31), new DateOnly(2027, 2, 28)],
            TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task Twelve_months_of_a_monthly_template_are_twelve_items()
    {
        var items = CommitmentProjector.Project([], [Monthly("Netflix", new DateOnly(2026, 6, 5), 5590)],
            Now, Today, Until, TimeZoneInfo.Utc, Ana);
        await Assert.That(items.Count).IsEqualTo(12);
    }

    [Test]
    [Arguments(RecurrenceFrequency.Monthly, 1200, 1200, 14400)]
    [Arguments(RecurrenceFrequency.Weekly, 1200, 5200, 62400)]
    [Arguments(RecurrenceFrequency.Annually, 12000, 1000, 12000)]
    public async Task Costs_normalize_to_month_and_year(RecurrenceFrequency f, long cents, long monthly, long yearly)
    {
        await Assert.That(CommitmentProjector.MonthlyCost(f, cents)).IsEqualTo(monthly);
        await Assert.That(CommitmentProjector.YearlyCost(f, cents)).IsEqualTo(yearly);
    }

    [Test]
    public async Task Kind_follows_the_expense_source()
    {
        await Assert.That(CommitmentProjector.KindOf(Guid.NewGuid(), null)).IsEqualTo(ExpenseKind.Recurring);
        await Assert.That(CommitmentProjector.KindOf(null, Guid.NewGuid())).IsEqualTo(ExpenseKind.Installment);
        await Assert.That(CommitmentProjector.KindOf(null, null)).IsEqualTo(ExpenseKind.OneOff);
    }

    [Test]
    public async Task Report_splits_the_period_by_type()
    {
        var nov = ReportPeriod.Parse(ReportGranularity.Month, "2026-11")!;
        ReportRow Row(long cents, ExpenseKind kind) =>
            new(Guid.NewGuid(), "x", new DateOnly(2026, 11, 5), cents, [new FundingSource(Ana, cents)], [new Allocation(Ana, cents)],
                Guid.NewGuid(), null, kind);

        var report = ReportBuilder.Build(
            [Row(300, ExpenseKind.Recurring), Row(100, ExpenseKind.OneOff), Row(200, ExpenseKind.Recurring)],
            nov, ReportPerspective.Household, Ana, Today);

        await Assert.That(report.ByType[0]).IsEqualTo(new TypeSlice(ExpenseKind.Recurring, 500, 2));
        await Assert.That(report.ByType[1]).IsEqualTo(new TypeSlice(ExpenseKind.OneOff, 100, 1));
    }
}
