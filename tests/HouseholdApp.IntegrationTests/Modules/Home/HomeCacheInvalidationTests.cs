using HouseholdApp.Application.Modules.Catalog;
using HouseholdApp.Application.Modules.Expenses.Domain;
using HouseholdApp.Application.Modules.Expenses.Infrastructure;
using HouseholdApp.Application.Modules.Home;
using HouseholdApp.Application.Modules.Home.Application.Operations;
using HouseholdApp.Application.Modules.Lists;
using HouseholdApp.Application.Modules.Lists.Application.Ports;
using HouseholdApp.Application.Modules.Tasks;
using HouseholdApp.Application.Modules.Tasks.Application.Ports;
using HouseholdApp.Application.Shared.Domain;
using HouseholdApp.Application.Shared.Events;
using HouseholdApp.Application.Shared.Identity;
using HouseholdApp.Application.Shared.Persistence;
using HouseholdApp.Application.Shared.Time;
using HouseholdApp.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using ZiggyCreatures.Caching.Fusion;

namespace HouseholdApp.IntegrationTests.Modules.Home;

/// <summary>Writes in Lists, Tasks and Expenses clear the household home through their events.</summary>
[ClassDataSource<PostgresFixture>(Shared = SharedType.PerTestSession)]
public sealed class HomeCacheInvalidationTests(PostgresFixture db) : IAsyncDisposable
{
    private readonly ServiceProvider _provider = BuildProvider(db);

    private static ServiceProvider BuildProvider(PostgresFixture db)
    {
        var services = new ServiceCollection();
        services.AddSingleton(db.DataSource);
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));
        services.AddSingleton<TimeProvider>(time);
        services.AddSingleton<IHouseholdClock>(new FakeHouseholdClock(time));
        services.AddScoped<MutableCurrentUser>();
        services.AddScoped<ICurrentUser>(sp => sp.GetRequiredService<MutableCurrentUser>());
        services.AddPersistence();
        services.AddFusionCache();
        services.AddCatalogModule();
        services.AddListsModule();
        services.AddTasksModule();
        services.AddHomeModule();
        services.AddEventBus();
        return services.BuildServiceProvider();
    }

    public async ValueTask DisposeAsync() => await _provider.DisposeAsync();

    private AsyncServiceScope Scope(Guid userId)
    {
        var scope = _provider.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<MutableCurrentUser>().Id = userId;
        return scope;
    }

    private IFusionCache Cache => _provider.GetRequiredService<IFusionCache>();

    private async Task SeedAsync(Guid householdId, Guid userId) =>
        await Cache.SetAsync(HomeCacheKeys.Dashboard(householdId, userId), "cached", tags: [HomeCacheKeys.Household(householdId)]);

    private async Task<bool> IsCachedAsync(Guid householdId, Guid userId) =>
        (await Cache.TryGetAsync<string>(HomeCacheKeys.Dashboard(householdId, userId))).HasValue;

    [Test]
    public async Task List_changes_clear_the_home_of_their_household_only()
    {
        var (user, household, other) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        Guid listId;
        await using (var s = Scope(user))
            listId = await s.ServiceProvider.GetRequiredService<IListCommands>().CreateListAsync(household, "Shopping");

        await SeedAsync(household, user);
        await SeedAsync(other, user);
        await using (var s = Scope(user))
            await s.ServiceProvider.GetRequiredService<IListCommands>().AddItemAsync(listId, "Milk", null, null);
        await Assert.That(await IsCachedAsync(household, user)).IsFalse();
        await Assert.That(await IsCachedAsync(other, user)).IsTrue();

        await SeedAsync(household, user);
        await using (var s = Scope(user))
            await s.ServiceProvider.GetRequiredService<IListCommands>().DeleteListAsync(listId);
        await Assert.That(await IsCachedAsync(household, user)).IsFalse();
    }

    [Test]
    public async Task Task_changes_clear_the_home()
    {
        var (user, household) = (Guid.NewGuid(), Guid.NewGuid());
        await SeedAsync(household, user);

        Guid taskId;
        await using (var s = Scope(user))
            taskId = await s.ServiceProvider.GetRequiredService<ITaskCommands>().CreateTaskAsync(household, "Clean", null, user, null);
        await Assert.That(await IsCachedAsync(household, user)).IsFalse();

        await SeedAsync(household, user);
        await using (var s = Scope(user))
            await s.ServiceProvider.GetRequiredService<ITaskCommands>().CompleteTaskAsync(taskId);
        await Assert.That(await IsCachedAsync(household, user)).IsFalse();
    }

    [Test]
    public async Task An_expense_saved_through_a_Marten_session_clears_the_home_as_sweeps_do()
    {
        var (user, household) = (Guid.NewGuid(), Guid.NewGuid());
        await SeedAsync(household, user);

        await using var scope = Scope(user);
        var factory = new ExpenseSessionFactory(
            ExpenseDocumentStore.For(db.ConnectionString), scope.ServiceProvider.GetRequiredService<IEventBus>());
        await using (var session = factory.OpenSession())
        {
            var expense = Expense.Record(household, Guid.NewGuid(), "Netflix", DateTimeOffset.UtcNow,
                [new FundingSource(user, 5590)], [new Allocation(user, 5590)], DateTimeOffset.UtcNow, user);
            session.Events.Append(expense.Id, expense.DomainEvents.ToArray());
            await session.SaveChangesAsync();
        }

        await Assert.That(await IsCachedAsync(household, user)).IsFalse();
    }
}
