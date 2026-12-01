using HouseholdApp.Application.Modules.Expenses.Application.Operations;
using HouseholdApp.Application.Modules.Expenses.Application.Ports;
using HouseholdApp.Application.Modules.Expenses.Domain;
using HouseholdApp.Application.Modules.Expenses.Infrastructure.Projections;
using HouseholdApp.Application.Shared.Domain;
using HouseholdApp.Application.Shared.Events;
using HouseholdApp.Application.Shared.Time;
using HouseholdApp.IntegrationTests.Infrastructure;
using Marten;
using Marten.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace HouseholdApp.IntegrationTests.Modules.Expenses;

// Own schema + serial: the sweep reads every due template in its schema.
[ClassDataSource<PostgresFixture>(Shared = SharedType.PerTestSession)]
[NotInParallel(nameof(RecurringExpenseCommandServiceTests))]
public sealed class RecurringExpenseCommandServiceTests(PostgresFixture db)
{
    private static readonly DateTimeOffset Now = new(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);
    private readonly Guid _householdId = Guid.NewGuid();
    private readonly Guid _groupId = Guid.NewGuid();
    private readonly Guid _ana = Guid.NewGuid();
    private readonly Guid _leo = Guid.NewGuid();

    private IDocumentStore Store => ExpenseDocumentStore.For(db.ConnectionString, "expenses_recurring_sweep_test");

    private RecurringExpenseCommandService BuildSut(IDocumentSession session, DateTimeOffset? now = null, IEventBus? bus = null, TimeZoneInfo? zone = null)
    {
        bus ??= new RecurringRecordingBus();
        return new(
            session, new FakeCurrentUser(_ana), new FakeTimeProvider(now ?? Now), bus,
            new RecurringSessionFactory(Store, bus), new FakeHouseholdClock(new FakeTimeProvider(now ?? Now), zone),
            NullLogger<RecurringExpenseCommandService>.Instance);
    }

    private static RecurrenceSchedule Monthly(int y, int m, int d) =>
        new(RecurrenceFrequency.Monthly, new DateOnly(y, m, d), new TimeOnly(9, 0));

    private async Task<Guid> CreateAsync(RecurrenceSchedule schedule, bool catchUp = false, DateTimeOffset? now = null,
        TimeZoneInfo? zone = null)
    {
        await ExpenseTestData.SeedGroupAsync(Store, _householdId, _groupId);
        await using var session = Store.LightweightSession();
        return await BuildSut(session, now, zone: zone).CreateAsync(
            _householdId, _groupId, "Rent", schedule,
            [new FundingSourceDto(_ana, 100_00)],
            [new AllocationDto(_ana, 50_00), new AllocationDto(_leo, 50_00)], catchUp);
    }

    private async Task SweepAsync(DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        await using var session = Store.LightweightSession();
        await BuildSut(session, now, zone: zone).RunSweepAsync();
    }

    private async Task<List<ExpenseReadModel>> ExpensesAsync(Guid templateId)
    {
        await using var qs = Store.QuerySession();
        return (await qs.Query<ExpenseReadModel>().Where(e => e.RecurringExpenseId == templateId).ToListAsync()).ToList();
    }

    private async Task<RecurringExpenseDocument> DocumentAsync(Guid templateId)
    {
        await using var qs = Store.QuerySession();
        return (await qs.LoadAsync<RecurringExpenseDocument>(templateId))!;
    }

    [Test]
    public async Task Create_with_catch_up_records_past_occurrences_in_the_same_transaction_and_hides_them_from_the_feed()
    {
        var bus = new RecurringRecordingBus();
        await ExpenseTestData.SeedGroupAsync(Store, _householdId, _groupId);
        Guid id;
        await using (var session = Store.LightweightSession(new SessionOptions { Listeners = { new HouseholdApp.Application.Modules.Expenses.Infrastructure.ExpenseEventPublishingListener(bus) } }))
        {
            id = await BuildSut(session, bus: bus).CreateAsync(
                _householdId, _groupId, "Rent", Monthly(2026, 9, 1),
                [new FundingSourceDto(_ana, 100_00)], [new AllocationDto(_ana, 100_00)], catchUp: true);
        }

        var expenses = await ExpensesAsync(id);
        await Assert.That(expenses.Select(e => e.Date.Month).Order()).IsEquivalentTo(new[] { 9, 10, 11 });

        await using var qs = Store.QuerySession();
        var rows = await qs.Query<ActivityEntry>().Where(a => a.RecurringExpenseId == id).ToListAsync();
        await Assert.That(rows.Select(r => r.Kind)).IsEquivalentTo(new[] { ActivityKind.RecurringExpenseCreated });
        await Assert.That((await DocumentAsync(id)).NextOccurrenceAt).IsEqualTo(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero));
    }

    [Test]
    public async Task Create_without_catch_up_records_nothing_for_a_past_first_date()
    {
        var id = await CreateAsync(Monthly(2026, 1, 15));

        await Assert.That(await ExpensesAsync(id)).IsEmpty();
    }

    [Test]
    public async Task Create_today_after_its_time_records_the_first_occurrence_immediately()
    {
        var id = await CreateAsync(Monthly(2026, 11, 10));

        var expenses = await ExpensesAsync(id);
        await Assert.That(expenses.Count).IsEqualTo(1);
        await Assert.That(expenses.Single().Date).IsEqualTo(new DateTimeOffset(2026, 11, 10, 0, 0, 0, TimeSpan.Zero));
        await Assert.That((await DocumentAsync(id)).NextOccurrenceAt)
            .IsEqualTo(new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero));
    }

    [Test]
    public async Task Create_rejects_a_group_of_another_household()
    {
        await ExpenseTestData.SeedGroupAsync(Store, _householdId, _groupId);
        await using var session = Store.LightweightSession();

        await Assert.That(async () => await BuildSut(session).CreateAsync(
                Guid.NewGuid(), _groupId, "Rent", Monthly(2026, 12, 1),
                [new FundingSourceDto(_ana, 100)], [new AllocationDto(_ana, 100)], false))
            .Throws<InvalidOperationException>();
    }

    [Test]
    public async Task Sweep_dates_an_evening_occurrence_on_the_household_day()
    {
        var saoPaulo = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");
        var schedule = new RecurrenceSchedule(RecurrenceFrequency.Monthly, new DateOnly(2026, 12, 31), new TimeOnly(22, 0));
        var id = await CreateAsync(schedule, zone: saoPaulo);

        await SweepAsync(new DateTimeOffset(2027, 1, 1, 0, 59, 0, TimeSpan.Zero), saoPaulo);
        await Assert.That(await ExpensesAsync(id)).IsEmpty();

        await SweepAsync(new DateTimeOffset(2027, 1, 1, 1, 0, 0, TimeSpan.Zero), saoPaulo);

        var expense = (await ExpensesAsync(id)).Single();
        await Assert.That(expense.Date).IsEqualTo(new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.Zero));
        await Assert.That((await DocumentAsync(id)).NextOccurrenceAt)
            .IsEqualTo(new DateTimeOffset(2027, 2, 1, 1, 0, 0, TimeSpan.Zero)); // 31 Jan 22:00 local
    }

    [Test]
    public async Task Sweep_records_a_due_occurrence_once_and_advances()
    {
        var id = await CreateAsync(Monthly(2026, 11, 20));

        await SweepAsync(new DateTimeOffset(2026, 11, 20, 9, 5, 0, TimeSpan.Zero));
        await SweepAsync(new DateTimeOffset(2026, 11, 20, 9, 10, 0, TimeSpan.Zero));

        var expenses = await ExpensesAsync(id);
        await Assert.That(expenses.Count).IsEqualTo(1);
        await Assert.That(expenses[0].Date).IsEqualTo(new DateTimeOffset(2026, 11, 20, 0, 0, 0, TimeSpan.Zero));
        await Assert.That((await DocumentAsync(id)).NextOccurrenceAt).IsEqualTo(new DateTimeOffset(2026, 12, 20, 9, 0, 0, TimeSpan.Zero));
    }

    [Test]
    public async Task Sweep_catches_up_after_downtime()
    {
        var id = await CreateAsync(Monthly(2026, 11, 20));

        await SweepAsync(new DateTimeOffset(2027, 1, 25, 12, 0, 0, TimeSpan.Zero));

        await Assert.That((await ExpensesAsync(id)).Count).IsEqualTo(3);
    }

    [Test]
    public async Task Sweep_does_not_record_a_second_expense_when_an_edit_moves_todays_time()
    {
        var id = await CreateAsync(Monthly(2026, 11, 20));
        await SweepAsync(new DateTimeOffset(2026, 11, 20, 9, 5, 0, TimeSpan.Zero));

        var noon = new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);
        await using (var session = Store.LightweightSession())
        {
            await BuildSut(session, noon).UpdateAsync(
                _householdId, id, "Rent", new RecurrenceSchedule(RecurrenceFrequency.Monthly, new DateOnly(2026, 11, 20), new TimeOnly(18, 0)),
                [new FundingSourceDto(_ana, 100_00)], [new AllocationDto(_ana, 100_00)], categoryId: null);
        }
        await SweepAsync(new DateTimeOffset(2026, 11, 20, 18, 5, 0, TimeSpan.Zero));

        await Assert.That((await ExpensesAsync(id)).Count).IsEqualTo(1);
        await Assert.That((await DocumentAsync(id)).NextOccurrenceAt).IsEqualTo(new DateTimeOffset(2026, 12, 20, 18, 0, 0, TimeSpan.Zero));
    }

    [Test]
    public async Task Sweep_never_recreates_a_voided_expense()
    {
        var id = await CreateAsync(Monthly(2026, 11, 20));
        await SweepAsync(new DateTimeOffset(2026, 11, 20, 9, 5, 0, TimeSpan.Zero));
        var expenseId = (await ExpensesAsync(id)).Single().Id;
        await using (var session = Store.LightweightSession())
        {
            var stream = await session.Events.FetchForWriting<Expense>(expenseId);
            stream.Aggregate!.Void("Mistake", Now, _ana);
            stream.AppendMany(stream.Aggregate.DomainEvents.ToArray());
            await session.SaveChangesAsync();
        }

        // Moving today's time puts the same date due again, so the sweep reaches the existing-stream check.
        await using (var session = Store.LightweightSession())
        {
            await BuildSut(session, new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero)).UpdateAsync(
                _householdId, id, "Rent",
                new RecurrenceSchedule(RecurrenceFrequency.Monthly, new DateOnly(2026, 11, 20), new TimeOnly(18, 0)),
                [new FundingSourceDto(_ana, 100_00)], [new AllocationDto(_ana, 50_00), new AllocationDto(_leo, 50_00)], categoryId: null);
        }
        await SweepAsync(new DateTimeOffset(2026, 11, 20, 18, 5, 0, TimeSpan.Zero));

        var expenses = await ExpensesAsync(id);
        await Assert.That(expenses.Count).IsEqualTo(1);
        await Assert.That(expenses[0].IsVoided).IsTrue();
        await Assert.That((await DocumentAsync(id)).NextOccurrenceAt).IsEqualTo(new DateTimeOffset(2026, 12, 20, 18, 0, 0, TimeSpan.Zero));
    }

    [Test]
    public async Task Sweep_skips_dates_while_the_group_is_deleted_and_continues_after_restore()
    {
        var id = await CreateAsync(Monthly(2026, 11, 20));
        await SetGroupDeletedAsync(new DateTimeOffset(2026, 11, 19, 0, 0, 0, TimeSpan.Zero));

        await SweepAsync(new DateTimeOffset(2026, 12, 21, 0, 0, 0, TimeSpan.Zero));
        await Assert.That(await ExpensesAsync(id)).IsEmpty();
        await Assert.That((await DocumentAsync(id)).NextOccurrenceAt)
            .IsEqualTo(new DateTimeOffset(2027, 1, 20, 9, 0, 0, TimeSpan.Zero));
        await using (var qs = Store.QuerySession())
        {
            var events = await qs.Events.FetchStreamAsync(id);
            var skipped = events.Select(e => e.Data).OfType<RecurringExpenseOccurred>().Where(o => o.Skipped).ToList();
            await Assert.That(skipped.Count).IsEqualTo(2);
        }

        await SweepAsync(new DateTimeOffset(2026, 12, 21, 0, 5, 0, TimeSpan.Zero));
        await Assert.That(await ExpensesAsync(id)).IsEmpty();

        await SetGroupDeletedAsync(null);
        await SweepAsync(new DateTimeOffset(2026, 12, 21, 0, 10, 0, TimeSpan.Zero));
        await Assert.That(await ExpensesAsync(id)).IsEmpty();

        await SweepAsync(new DateTimeOffset(2027, 1, 21, 0, 0, 0, TimeSpan.Zero));
        var expenses = await ExpensesAsync(id);
        await Assert.That(expenses.Count).IsEqualTo(1);
        await Assert.That(expenses[0].Date).IsEqualTo(new DateTimeOffset(2027, 1, 20, 0, 0, 0, TimeSpan.Zero));
    }

    [Test]
    public async Task Sweep_skips_an_ended_template()
    {
        var id = await CreateAsync(Monthly(2026, 11, 20));
        await using (var session = Store.LightweightSession())
            await BuildSut(session).EndAsync(_householdId, id);

        await SweepAsync(new DateTimeOffset(2026, 11, 21, 0, 0, 0, TimeSpan.Zero));

        await Assert.That(await ExpensesAsync(id)).IsEmpty();
    }

    [Test]
    public async Task Update_rejects_another_households_template()
    {
        var id = await CreateAsync(Monthly(2026, 12, 1));
        await using var session = Store.LightweightSession();
        var sut = BuildSut(session);

        await Assert.That(async () => await sut.UpdateAsync(
                Guid.NewGuid(), id, "Hacked", Monthly(2026, 12, 1),
                [new FundingSourceDto(_ana, 1)], [new AllocationDto(_ana, 1)], categoryId: null))
            .Throws<InvalidOperationException>();
    }

    [Test]
    public async Task End_rejects_another_households_template()
    {
        var id = await CreateAsync(Monthly(2026, 12, 1));
        await using var session = Store.LightweightSession();

        await Assert.That(async () => await BuildSut(session).EndAsync(Guid.NewGuid(), id))
            .Throws<InvalidOperationException>();
    }

    [Test]
    public async Task Sweep_skips_a_paused_template()
    {
        var id = await CreateAsync(Monthly(2026, 11, 20));
        await using (var session = Store.LightweightSession())
            await BuildSut(session).PauseAsync(_householdId, id);

        await SweepAsync(new DateTimeOffset(2026, 11, 21, 0, 0, 0, TimeSpan.Zero));

        await Assert.That(await ExpensesAsync(id)).IsEmpty();
    }

    [Test]
    public async Task Resume_skips_dates_missed_while_paused()
    {
        var id = await CreateAsync(new RecurrenceSchedule(RecurrenceFrequency.Daily, new DateOnly(2026, 11, 11), new TimeOnly(9, 0)));
        await using (var session = Store.LightweightSession())
            await BuildSut(session).PauseAsync(_householdId, id);
        var resumeAt = Now.AddDays(3);
        await using (var session = Store.LightweightSession())
            await BuildSut(session, resumeAt).ResumeAsync(_householdId, id);

        await SweepAsync(resumeAt);

        await Assert.That(await ExpensesAsync(id)).IsEmpty();
        var doc = await DocumentAsync(id);
        await Assert.That(doc.Status).IsEqualTo(RecurringExpenseStatus.Active);
        await Assert.That(doc.NextOccurrenceAt).IsEqualTo(new DateTimeOffset(2026, 11, 14, 9, 0, 0, TimeSpan.Zero));
    }

    [Test]
    public async Task Pause_and_resume_write_history_rows()
    {
        var id = await CreateAsync(Monthly(2026, 12, 1));
        await using (var session = Store.LightweightSession())
            await BuildSut(session).PauseAsync(_householdId, id);
        await using (var session = Store.LightweightSession())
            await BuildSut(session).ResumeAsync(_householdId, id);

        await using var qs = Store.QuerySession();
        var rows = await qs.Query<ActivityEntry>().Where(a => a.RecurringExpenseId == id).ToListAsync();
        await Assert.That(rows.Select(r => r.Kind)).Contains(ActivityKind.RecurringExpensePaused);
        await Assert.That(rows.Select(r => r.Kind)).Contains(ActivityKind.RecurringExpenseResumed);
    }

    [Test]
    public async Task Pause_rejects_another_households_template()
    {
        var id = await CreateAsync(Monthly(2026, 12, 1));
        await using var session = Store.LightweightSession();

        await Assert.That(async () => await BuildSut(session).PauseAsync(Guid.NewGuid(), id))
            .Throws<InvalidOperationException>();
    }

    [Test]
    public async Task Resume_rejects_another_households_template()
    {
        var id = await CreateAsync(Monthly(2026, 12, 1));
        await using (var session = Store.LightweightSession())
            await BuildSut(session).PauseAsync(_householdId, id);
        await using var other = Store.LightweightSession();

        await Assert.That(async () => await BuildSut(other).ResumeAsync(Guid.NewGuid(), id))
            .Throws<InvalidOperationException>();
    }

    private async Task SetGroupDeletedAsync(DateTimeOffset? deletedAt)
    {
        await using var s = Store.LightweightSession();
        s.Store(new ExpenseGroupDocument { Id = _groupId, HouseholdId = _householdId, Name = "Group", DeletedAt = deletedAt });
        await s.SaveChangesAsync();
    }
}

file sealed class RecurringSessionFactory(IDocumentStore store, IEventBus bus) : ISessionFactory
{
    public IQuerySession QuerySession() => store.QuerySession();

    public IDocumentSession OpenSession() => store.LightweightSession(new SessionOptions
    {
        Timeout = 10,
        Listeners = { new HouseholdApp.Application.Modules.Expenses.Infrastructure.ExpenseEventPublishingListener(bus) }
    });
}

file sealed class RecurringRecordingBus : IEventBus
{
    public void Enqueue(IDomainEvent @event) { }
    public void Discard() { }
    public Task FlushTransactionalAsync(CancellationToken ct = default) => Task.CompletedTask;
    public Task FlushDeferredAsync(CancellationToken ct = default) => Task.CompletedTask;
}
