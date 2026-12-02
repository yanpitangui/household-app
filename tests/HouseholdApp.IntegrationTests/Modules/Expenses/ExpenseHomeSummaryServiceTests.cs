using System.Text.Json;
using HouseholdApp.Application.Modules.Expenses.Application.Operations;
using HouseholdApp.Application.Modules.Expenses.Application.Ports;
using HouseholdApp.Application.Modules.Expenses.Domain;
using HouseholdApp.Application.Modules.Expenses.Infrastructure.Projections;
using HouseholdApp.Application.Modules.Households.Application.Ports;
using HouseholdApp.Application.Modules.Identity.Application.Ports;
using HouseholdApp.Application.Shared.Domain;
using HouseholdApp.Application.Shared.Events;
using HouseholdApp.IntegrationTests.Infrastructure;
using Marten;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace HouseholdApp.IntegrationTests.Modules.Expenses;

[ClassDataSource<PostgresFixture>(Shared = SharedType.PerTestSession)]
public sealed class ExpenseHomeSummaryServiceTests(PostgresFixture db)
{
    private static readonly Guid Ana = Guid.NewGuid();
    private static readonly Guid Leo = Guid.NewGuid();
    private static readonly Guid Bia = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);

    private readonly Guid _household = Guid.NewGuid();
    private readonly Guid _home = Guid.NewGuid();
    private readonly IUserQuery _users = Substitute.For<IUserQuery>();
    private readonly IHouseholdQueries _households = Substitute.For<IHouseholdQueries>();

    private IDocumentStore Store => ExpenseDocumentStore.For(db.ConnectionString);

    [Before(Test)]
    public void StubUsersAndMembers()
    {
        _users.GetByIdsAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>()).Returns(
        [
            new UserProfile(Ana, "ana", "ana@example.com", "Ana", null),
            new UserProfile(Leo, "leo", "leo@example.com", "Leo", null),
            new UserProfile(Bia, "bia", "bia@example.com", "Bia", null)
        ]);
        // Bia appears in the ledger but has left the household.
        _households.GetMembersAsync(_household, Arg.Any<CancellationToken>()).Returns(
            [new HouseholdMemberDto(Ana, "Ana", "Owner", null), new HouseholdMemberDto(Leo, "Leo", "Member", null)]);
    }

    private ExpenseHomeSummaryService Sut(IQuerySession qs) =>
        new(qs, _users, _households, new FakeHouseholdClock(new FakeTimeProvider(Now)), new FakeTimeProvider(Now));

    private ExpenseQueryService Queries(IQuerySession qs) =>
        new(qs, _users, _households, new FakeTimeProvider(Now), new FakeHouseholdClock(new FakeTimeProvider(Now)));

    private static ExpenseCommandService Commands(IDocumentSession s) => new(s, new FakeCurrentUser(Ana), new FakeTimeProvider(Now));

    private Task<Guid> RecordAsync(
        ExpenseCommandService commands, Guid group, string description, string date, Guid payer, Guid other, long eachCents) =>
        commands.RecordExpenseAsync(_household, group, description, DateTimeOffset.Parse(date + "T00:00:00Z"),
            [new FundingSourceDto(payer, eachCents * 2)],
            [new AllocationDto(payer, eachCents), new AllocationDto(other, eachCents)]);

    private static string Json<T>(T value) => JsonSerializer.Serialize(value);

    // Live and deleted groups, a former member in the ledger, an uncategorized expense, a plan with one installment
    // created and one upcoming, and a recurring template.
    private async Task SeedHouseholdAsync()
    {
        var trip = Guid.NewGuid();
        await ExpenseTestData.SeedGroupAsync(Store, _household, _home, "Home");
        await ExpenseTestData.SeedGroupAsync(Store, _household, trip, "Trip");

        await using (var session = Store.LightweightSession())
        {
            var commands = Commands(session);
            await RecordAsync(commands, _home, "Mercado", "2026-11-03", Ana, Leo, 500);
            await RecordAsync(commands, _home, "Farmácia", "2026-11-04", Bia, Ana, 300);
            await RecordAsync(commands, trip, "Hotel", "2026-11-05", Leo, Ana, 2000);
        }

        // #1 (Oct 25) is already created, #2 (Nov 25) is upcoming.
        await using (var session = Store.LightweightSession())
        {
            var plans = new InstallmentPlanCommandService(
                session, new FakeCurrentUser(Ana), new FakeTimeProvider(Now), new FakeHouseholdClock(new FakeTimeProvider(Now)),
                Substitute.For<IEventBus>(), Substitute.For<ISessionFactory>(), NullLogger<InstallmentPlanCommandService>.Instance);
            await plans.CreateAsync(_household, _home, "Sofá", Ana, 100000, 0, 4,
                new DateOnly(2026, 10, 25), new DateOnly(2026, 10, 25), [new AllocationDto(Ana, 50000), new AllocationDto(Leo, 50000)]);
        }

        var template = RecurringExpense.Create(
            _household, _home, "Internet", [new FundingSource(Leo, 12000)],
            [new Allocation(Ana, 6000), new Allocation(Leo, 6000)],
            new RecurrenceSchedule(RecurrenceFrequency.Monthly, new DateOnly(2026, 11, 28), new TimeOnly(9, 0)),
            TimeZoneInfo.Utc, catchUp: false, Now, Ana);
        await using (var session = Store.LightweightSession())
        {
            session.Events.StartStream(template.Id, template.DomainEvents.ToArray());
            await session.SaveChangesAsync();
        }

        // A deleted group drops out of every part of the summary.
        await using (var session = Store.LightweightSession())
            await Commands(session).DeleteExpenseGroupAsync(_household, trip);
    }

    [Test]
    public async Task Upcoming_and_balances_match_what_their_own_pages_show()
    {
        await SeedHouseholdAsync();

        await using var qs = Store.QuerySession();
        var summary = await Sut(qs).GetAsync(_household, Ana);
        var upcoming = (await Queries(qs).GetExpensesIndexAsync(_household, Ana)).Upcoming;
        var balances = await Queries(qs).GetBalancesAsync(_household, Ana);

        await Assert.That(summary.Upcoming.Items.Select(i => i.Description).Order()).IsEquivalentTo(new[] { "Internet", "Sofá" });
        await Assert.That(summary.Balances.Any(b => b.IsFormerMember)).IsTrue();
        await Assert.That(Json(summary.Upcoming)).IsEqualTo(Json(upcoming));
        await Assert.That(Json(summary.Balances)).IsEqualTo(Json(balances));
    }

    [Test]
    public async Task Expenses_index_count_matches_its_own_read_and_group_page_upcoming_is_the_index_one_for_that_group()
    {
        await SeedHouseholdAsync();

        await using var qs = Store.QuerySession();
        var index = await Queries(qs).GetExpensesIndexAsync(_household, Ana);
        var group = await Queries(qs).GetGroupPageAsync(_household, _home, Ana);

        await Assert.That(index.Upcoming.Items).IsNotEmpty();
        await Assert.That(index.UncategorizedCount).IsGreaterThan(0);
        await Assert.That(index.UncategorizedCount).IsEqualTo(await Queries(qs).CountUncategorizedAsync(_household));
        // Every upcoming item lives in Home, so its group page shows the same strip.
        await Assert.That(Json(group!.Upcoming)).IsEqualTo(Json(index.Upcoming));
        await Assert.That(group.Schedule).IsEqualTo(new GroupScheduleCounts(ActiveRecurring: 1, ActivePlans: 1));
    }

    [Test]
    public async Task Month_glance_compares_the_month_so_far_with_earlier_months_on_the_same_day()
    {
        await ExpenseTestData.SeedGroupAsync(Store, _household, _home, "Home");
        await using (var session = Store.LightweightSession())
        {
            var commands = Commands(session);
            await RecordAsync(commands, _home, "Outubro", "2026-10-05", Ana, Bia, 500);        // by day 20 of October
            await RecordAsync(commands, _home, "Outubro tarde", "2026-10-25", Ana, Bia, 2500); // after day 20, not counted
            await RecordAsync(commands, _home, "Novembro", "2026-11-03", Ana, Bia, 700);
            await RecordAsync(commands, _home, "Futura", "2026-11-28", Ana, Bia, 4500);        // ahead of today
        }

        await using var qs = Store.QuerySession();
        var glance = (await Sut(qs).GetAsync(_household, Ana)).Month;

        await Assert.That(glance.Month).IsEqualTo(new DateOnly(2026, 11, 1));
        await Assert.That(glance.SoFarCents).IsEqualTo(1400);
        await Assert.That(glance.UsualCents).IsEqualTo(1000);
        await Assert.That(glance.ComparisonMonths).IsEqualTo(1);
        await Assert.That(glance.TopIsUncategorized).IsTrue();
        await Assert.That(glance.TopCategoryCents).IsEqualTo(1400);
    }
}
