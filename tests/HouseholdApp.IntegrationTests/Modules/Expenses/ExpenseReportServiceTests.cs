using HouseholdApp.Application.Modules.Expenses.Application.Operations;
using HouseholdApp.Application.Modules.Expenses.Application.Ports;
using HouseholdApp.Application.Modules.Expenses.Application.Reports;
using HouseholdApp.Application.Modules.Expenses.Domain;
using HouseholdApp.Application.Modules.Identity.Application.Ports;
using HouseholdApp.Application.Shared.Domain;
using HouseholdApp.IntegrationTests.Infrastructure;
using Marten;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace HouseholdApp.IntegrationTests.Modules.Expenses;

[ClassDataSource<PostgresFixture>(Shared = SharedType.PerTestSession)]
public sealed class ExpenseReportServiceTests(PostgresFixture db)
{
    private static readonly Guid Ana = Guid.NewGuid();
    private static readonly Guid Bia = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);
    private static readonly ReportPeriod Nov = ReportPeriod.Parse(ReportGranularity.Month, "2026-11")!;

    private IDocumentStore Store => ExpenseDocumentStore.For(db.ConnectionString);

    private static ExpenseCommandService Commands(IDocumentSession s) => new(s, new FakeCurrentUser(Ana), new FakeTimeProvider(Now));

    private static ExpenseReportService Sut(IQuerySession s)
    {
        var users = Substitute.For<IUserQuery>();
        users.GetByIdsAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>()).Returns(
            [new UserProfile(Ana, "ana", "ana@example.com", "Ana", null), new UserProfile(Bia, "bia", "bia@example.com", "Bia", null)]);
        return new(s, users, new FakeHouseholdClock(new FakeTimeProvider(Now)), new FakeTimeProvider(Now));
    }

    private static Task<Guid> RecordAsync(ExpenseCommandService sut, Guid household, Guid group, string description,
        string date, long anaShare, long biaShare) =>
        sut.RecordExpenseAsync(household, group, description, DateTimeOffset.Parse(date + "T00:00:00Z"),
            [new FundingSourceDto(Ana, anaShare + biaShare)],
            [new AllocationDto(Ana, anaShare), new AllocationDto(Bia, biaShare)]);

    [Test]
    public async Task Report_counts_only_live_expenses_of_live_groups_in_the_period()
    {
        var household = Guid.NewGuid();
        var home = Guid.NewGuid();
        var trip = Guid.NewGuid();
        await ExpenseTestData.SeedGroupAsync(Store, household, home, "Home");
        await ExpenseTestData.SeedGroupAsync(Store, household, trip, "Trip");
        await using var session = Store.LightweightSession();
        var commands = Commands(session);
        await RecordAsync(commands, household, home, "Mercado", "2026-11-02", 300, 300);
        await RecordAsync(commands, household, home, "Outubro", "2026-10-31", 100, 100);
        var voided = await RecordAsync(commands, household, home, "Engano", "2026-11-05", 5000, 5000);
        await commands.VoidExpenseAsync(household, voided, null);
        await RecordAsync(commands, household, trip, "Hotel", "2026-11-10", 1000, 1000);
        await commands.DeleteExpenseGroupAsync(household, trip);

        await using var qs = Store.QuerySession();
        var household_ = await Sut(qs).GetReportAsync(household, Ana, Nov, ReportPerspective.Household);
        var me = await Sut(qs).GetReportAsync(household, Ana, Nov, ReportPerspective.Me);

        await Assert.That(household_.Totals.TotalCents).IsEqualTo(600);
        await Assert.That(household_.Totals.PreviousCents).IsEqualTo(200);
        await Assert.That(me.Totals.TotalCents).IsEqualTo(300);
        await Assert.That(household_.ByGroup.Single().Name).IsEqualTo("Home");
        await Assert.That(household_.ByCategory.Single().Category).IsNull();
        await Assert.That(household_.Members.Single(m => m.UserId == Ana).PaidCents).IsEqualTo(600);
        await Assert.That(household_.Members.Single(m => m.UserId == Bia).ShareCents).IsEqualTo(300);
    }

    [Test]
    public async Task Drill_down_lists_the_period_expenses_of_one_group_largest_first()
    {
        var household = Guid.NewGuid();
        var home = Guid.NewGuid();
        var other = Guid.NewGuid();
        await ExpenseTestData.SeedGroupAsync(Store, household, home, "Home");
        await ExpenseTestData.SeedGroupAsync(Store, household, other, "Other");
        await using var session = Store.LightweightSession();
        var commands = Commands(session);
        await RecordAsync(commands, household, home, "Small", "2026-11-02", 100, 0);
        await RecordAsync(commands, household, home, "Big", "2026-11-03", 900, 0);
        await RecordAsync(commands, household, other, "Elsewhere", "2026-11-04", 5000, 0);
        await RecordAsync(commands, household, home, "Last month", "2026-10-04", 5000, 0);

        await using var qs = Store.QuerySession();
        var items = await Sut(qs).ListExpensesAsync(household, Ana, Nov, ReportPerspective.Household, new ReportFilter(GroupId: home));

        await Assert.That(items.Select(i => i.Description)).IsEquivalentTo(["Big", "Small"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task Commitments_project_active_plans_and_templates_of_live_groups()
    {
        var household = Guid.NewGuid();
        var home = Guid.NewGuid();
        var gone = Guid.NewGuid();
        await ExpenseTestData.SeedGroupAsync(Store, household, home, "Home");
        await ExpenseTestData.SeedGroupAsync(Store, household, gone, "Gone");
        var today = DateOnly.FromDateTime(Now.UtcDateTime);
        await using var session = Store.LightweightSession();

        // 4 x R$ 100 starting next month, split evenly.
        var plan = InstallmentPlan.Create(household, home, "Sofá", Ana, 40000, 0, 4, today, today.AddMonths(1),
            [new Allocation(Ana, 20000), new Allocation(Bia, 20000)], today, Now, Ana);
        session.Events.StartStream(plan.Id, plan.DomainEvents.ToArray());
        var rent = RecurringExpense.Create(household, home, "Aluguel", [new FundingSource(Ana, 200000)],
            [new Allocation(Ana, 100000), new Allocation(Bia, 100000)],
            new RecurrenceSchedule(RecurrenceFrequency.Monthly, today.AddDays(5), new TimeOnly(12, 0)), TimeZoneInfo.Utc,
            catchUp: false, Now, Ana);
        session.Events.StartStream(rent.Id, rent.DomainEvents.ToArray());
        var elsewhere = RecurringExpense.Create(household, gone, "Gym", [new FundingSource(Ana, 9900)], [new Allocation(Ana, 9900)],
            new RecurrenceSchedule(RecurrenceFrequency.Monthly, today.AddDays(5), new TimeOnly(12, 0)), TimeZoneInfo.Utc,
            catchUp: false, Now, Ana);
        session.Events.StartStream(elsewhere.Id, elsewhere.DomainEvents.ToArray());
        await session.SaveChangesAsync();
        await Commands(session).DeleteExpenseGroupAsync(household, gone);
        await RecordAsync(Commands(session), household, home, "Mercado", "2026-11-02", 300, 300);

        await using var qs = Store.QuerySession();
        var report = await Sut(qs).GetCommitmentsAsync(household, Ana, ReportPerspective.Household);
        var mine = await Sut(qs).GetCommitmentsAsync(household, Ana, ReportPerspective.Me);

        await Assert.That(report.Months.Count).IsEqualTo(12);
        await Assert.That(report.Months.Sum(m => m.InstallmentCents)).IsEqualTo(40000);
        await Assert.That(report.Months.Sum(m => m.RecurringCents)).IsEqualTo(12 * 200000);
        await Assert.That(report.Plans.Single().RemainingCents).IsEqualTo(40000);
        await Assert.That(report.Plans.Single().Done).IsEqualTo(0);
        await Assert.That(report.Recurring.Single().Description).IsEqualTo("Aluguel");
        await Assert.That(report.MonthlyFixedCents).IsEqualTo(200000 + 10000);
        await Assert.That(mine.NextTwelveMonthsCents).IsEqualTo(report.NextTwelveMonthsCents / 2);

        // Installments from Dec 20 to Mar 20: the cost steps down to zero in April.
        await Assert.That(report.Payoff.Steps.Select(s => s.Cents)).IsEquivalentTo(
            [0L, 10000L, 10000L, 10000L, 10000L, 0L], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(report.Payoff.FreeFrom).IsEqualTo(new DateOnly(2027, 4, 1));
        await Assert.That(mine.Payoff.Milestones.Single().DropCents).IsEqualTo(5000);
        await Assert.That(report.KindHistory[^1]).IsEqualTo(new KindMonth(new DateOnly(2026, 11, 1), 600, 0, 0));
    }

    [Test]
    public async Task Insights_forecast_the_month_in_progress_with_what_templates_will_create()
    {
        var household = Guid.NewGuid();
        var home = Guid.NewGuid();
        await ExpenseTestData.SeedGroupAsync(Store, household, home, "Home");
        var today = DateOnly.FromDateTime(Now.UtcDateTime);
        await using var session = Store.LightweightSession();

        // Netflix fires on Nov 23, after today (Nov 20).
        var netflix = RecurringExpense.Create(household, home, "Netflix", [new FundingSource(Ana, 5590)], [new Allocation(Ana, 5590)],
            new RecurrenceSchedule(RecurrenceFrequency.Monthly, today.AddDays(3), new TimeOnly(12, 0)), TimeZoneInfo.Utc,
            catchUp: false, Now, Ana);
        session.Events.StartStream(netflix.Id, netflix.DomainEvents.ToArray());
        await session.SaveChangesAsync();
        var commands = Commands(session);
        await RecordAsync(commands, household, home, "Late October", "2026-10-25", 400, 0);
        await RecordAsync(commands, household, home, "Dinner", "2026-11-02", 500, 500);

        await using var qs = Store.QuerySession();
        var current = await Sut(qs).GetInsightsAsync(household, Ana, Nov, ReportPerspective.Household);
        var past = await Sut(qs).GetInsightsAsync(household, Ana, Nov.Previous, ReportPerspective.Household);

        // 1000 so far + Netflix 5590 + October's 400 of one-offs after day 20.
        await Assert.That(current.Totals.Pace!.ForecastCents).IsEqualTo(1000 + 5590 + 400);
        await Assert.That(past.Totals.Pace!.Forecast).IsNull();
    }

    [Test]
    public async Task Insights_list_recurring_amount_changes_and_replay_the_balance_with_settlements()
    {
        var household = Guid.NewGuid();
        var home = Guid.NewGuid();
        await ExpenseTestData.SeedGroupAsync(Store, household, home, "Home");
        var today = DateOnly.FromDateTime(Now.UtcDateTime);
        await using var session = Store.LightweightSession();

        var netflix = RecurringExpense.Create(household, home, "Netflix", [new FundingSource(Ana, 3990)], [new Allocation(Ana, 3990)],
            new RecurrenceSchedule(RecurrenceFrequency.Monthly, today.AddDays(3), new TimeOnly(12, 0)), TimeZoneInfo.Utc,
            catchUp: false, Now.AddDays(-30), Ana);
        session.Events.StartStream(netflix.Id, netflix.DomainEvents.ToArray());
        netflix.ClearEvents();
        netflix.Update("Netflix", [new FundingSource(Ana, 5590)], [new Allocation(Ana, 5590)], netflix.Schedule, TimeZoneInfo.Utc,
            Now.AddDays(-2), Ana, null);
        session.Events.Append(netflix.Id, netflix.DomainEvents.ToArray());
        await session.SaveChangesAsync();

        var commands = Commands(session);
        await RecordAsync(commands, household, home, "Dinner", "2026-11-02", 500, 500);
        await commands.RecordGroupSettlementAsync(household, home, Bia, Ana, 300, Now);

        await using var qs = Store.QuerySession();
        var insights = await Sut(qs).GetInsightsAsync(household, Ana, Nov, ReportPerspective.Household);

        await Assert.That(insights.RecurringChanges.Single()).IsEqualTo(
            new RecurringPriceChange(netflix.Id, "Netflix", today.AddDays(-2), 3990, 5590));
        await Assert.That(insights.Balance[^1].Cents).IsEqualTo(500 - 300);
        await Assert.That(insights.Settlements[^1].ReceivedCents).IsEqualTo(300);
        var fronting = insights.Fronting.Single();
        await Assert.That(fronting.OtherId).IsEqualTo(Bia);
        await Assert.That(fronting.YouFronted.Single().Description).IsEqualTo("Dinner");
        await Assert.That(fronting.YouOweCents).IsEqualTo(-500);
        await Assert.That(fronting.Settled!.DaysAgo).IsEqualTo(0);
    }

    [Test]
    public async Task Insights_balance_opens_with_the_net_of_live_expenses_older_than_the_chart()
    {
        var household = Guid.NewGuid();
        var home = Guid.NewGuid();
        var trip = Guid.NewGuid();
        await ExpenseTestData.SeedGroupAsync(Store, household, home, "Home");
        await ExpenseTestData.SeedGroupAsync(Store, household, trip, "Trip");
        await using var session = Store.LightweightSession();
        var commands = Commands(session);
        await RecordAsync(commands, household, home, "Old dinner", "2023-03-10", 400, 600);  // Ana paid 1000, her share 400: +600
        var voided = await RecordAsync(commands, household, home, "Mistake", "2023-04-01", 0, 9000);
        await commands.VoidExpenseAsync(household, voided, null);
        await RecordAsync(commands, household, trip, "Old hotel", "2023-05-01", 0, 7000);    // group deleted below
        await commands.DeleteExpenseGroupAsync(household, trip);
        await RecordAsync(commands, household, home, "Dinner", "2026-11-02", 500, 500);       // +500, inside the chart

        await using var qs = Store.QuerySession();
        var insights = await Sut(qs).GetInsightsAsync(household, Ana, Nov, ReportPerspective.Household);

        await Assert.That(insights.Balance[0].Cents).IsEqualTo(600);
        await Assert.That(insights.Balance[^1].Cents).IsEqualTo(600 + 500);
    }
}
