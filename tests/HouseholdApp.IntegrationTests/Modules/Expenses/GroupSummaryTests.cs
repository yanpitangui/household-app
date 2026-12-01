using HouseholdApp.Application.Modules.Expenses.Application.Operations;
using HouseholdApp.Application.Modules.Expenses.Application.Ports;
using HouseholdApp.Application.Modules.Expenses.Application.Reports;
using HouseholdApp.Application.Modules.Expenses.Domain;
using HouseholdApp.Application.Modules.Expenses.Infrastructure;
using HouseholdApp.Application.Shared.Events;
using HouseholdApp.IntegrationTests.Infrastructure;
using Marten;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using ZiggyCreatures.Caching.Fusion;

namespace HouseholdApp.IntegrationTests.Modules.Expenses;

[ClassDataSource<PostgresFixture>(Shared = SharedType.PerTestSession)]
public sealed class GroupSummaryTests(PostgresFixture db) : IAsyncDisposable
{
    private static readonly Guid Ana = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);

    private readonly ServiceProvider _provider = BuildProvider();

    private static ServiceProvider BuildProvider()
    {
        var services = new ServiceCollection();
        services.AddFusionCache();
        services.AddEventBus();
        services.AddEventHandler<ExpenseRecorded, ExpenseSummaryCacheInvalidationHandler>();
        services.AddEventHandler<ExpenseVoided, ExpenseSummaryCacheInvalidationHandler>();
        services.AddEventHandler<ExpenseGroupDeleted, ExpenseSummaryCacheInvalidationHandler>();
        services.AddEventHandler<SettlementRecorded, ExpenseSummaryCacheInvalidationHandler>();
        return services.BuildServiceProvider();
    }

    public async ValueTask DisposeAsync() => await _provider.DisposeAsync();

    private IDocumentStore Store => ExpenseDocumentStore.For(db.ConnectionString);

    // Commands save through a session whose listener publishes to the scope's bus, as in the app.
    private static ExpenseCommandService Commands(IDocumentStore store, IServiceProvider scope) =>
        new(new ExpenseSessionFactory(store, scope.GetRequiredService<IEventBus>()).OpenSession(),
            new FakeCurrentUser(Ana), new FakeTimeProvider(Now));

    private IGroupSummaries Summaries(IQuerySession qs) =>
        new CachingGroupSummaries(new GroupSummaryService(qs), _provider.GetRequiredService<IFusionCache>());

    private static Task<Guid> RecordAsync(ExpenseCommandService c, Guid household, Guid group, string date, long cents) =>
        c.RecordExpenseAsync(household, group, "x", DateTimeOffset.Parse(date + "T00:00:00Z"),
            [new FundingSourceDto(Ana, cents)], [new AllocationDto(Ana, cents)]);

    [Test]
    public async Task Summary_counts_the_groups_live_expenses_and_follows_new_ones()
    {
        var (household, trip, other) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await ExpenseTestData.SeedGroupAsync(Store, household, trip, "Trip");
        await ExpenseTestData.SeedGroupAsync(Store, household, other, "Other");
        await using var scope = _provider.CreateAsyncScope();
        var commands = Commands(Store, scope.ServiceProvider);
        await RecordAsync(commands, household, trip, "2026-07-01", 1000);
        var voided = await RecordAsync(commands, household, trip, "2026-07-02", 9000);
        await commands.VoidExpenseAsync(household, voided, null);
        await RecordAsync(commands, household, other, "2026-07-02", 5000);

        await using var qs = Store.QuerySession();
        var first = await Summaries(qs).GetAsync(household, trip);
        await Assert.That(first!.TotalCents).IsEqualTo(1000);

        // Cached until an expense event clears it.
        await RecordAsync(commands, household, trip, "2026-07-05", 500);
        var second = await Summaries(qs).GetAsync(household, trip);
        await Assert.That(second!.TotalCents).IsEqualTo(1500);
        await Assert.That(second.Days).IsEqualTo(5);
    }

    [Test]
    public async Task A_deleted_group_has_no_summary()
    {
        var (household, trip) = (Guid.NewGuid(), Guid.NewGuid());
        await ExpenseTestData.SeedGroupAsync(Store, household, trip, "Trip");
        await using var scope = _provider.CreateAsyncScope();
        var commands = Commands(Store, scope.ServiceProvider);
        await RecordAsync(commands, household, trip, "2026-07-01", 1000);

        await using var qs = Store.QuerySession();
        await Assert.That(await Summaries(qs).GetAsync(household, trip)).IsNotNull();
        await commands.DeleteExpenseGroupAsync(household, trip);
        await Assert.That(await Summaries(qs).GetAsync(household, trip)).IsNull();
    }

    [Test]
    public async Task Year_review_is_cached_until_a_settlement_clears_it()
    {
        var bia = Guid.NewGuid();
        var (household, home) = (Guid.NewGuid(), Guid.NewGuid());
        await ExpenseTestData.SeedGroupAsync(Store, household, home, "Home");
        await using var scope = _provider.CreateAsyncScope();
        var commands = Commands(Store, scope.ServiceProvider);
        await commands.RecordExpenseAsync(household, home, "Mercado", DateTimeOffset.Parse("2026-03-01T00:00:00Z"),
            [new FundingSourceDto(Ana, 1000)], [new AllocationDto(Ana, 500), new AllocationDto(bia, 500)]);

        await using var qs = Store.QuerySession();
        IYearReviews Reviews() => new CachingYearReviews(
            new YearReviewService(qs, new FakeHouseholdClock(new FakeTimeProvider(Now))),
            _provider.GetRequiredService<IFusionCache>(), new FakeHouseholdClock(new FakeTimeProvider(Now)));

        var before = await Reviews().GetAsync(household, Ana, 2026, ReportPerspective.Household);
        await Assert.That(before.TotalCents).IsEqualTo(1000);
        await Assert.That(before.SettlementCount).IsEqualTo(0);

        await commands.RecordGroupSettlementAsync(household, home, bia, Ana, 500, DateTimeOffset.Parse("2026-04-01T00:00:00Z"));

        var after = await Reviews().GetAsync(household, Ana, 2026, ReportPerspective.Household);
        await Assert.That(after.SettlementCount).IsEqualTo(1);
        await Assert.That(after.SettlementCents).IsEqualTo(500);
    }
}
