using HouseholdApp.Application.Modules.Expenses.Application.Operations;
using HouseholdApp.Application.Modules.Expenses.Application.Ports;
using HouseholdApp.Application.Modules.Expenses.Application.Reports;
using HouseholdApp.Application.Modules.Identity.Application.Ports;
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
        return new(s, users, new FakeHouseholdClock(new FakeTimeProvider(Now)));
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
}
