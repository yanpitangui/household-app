using HouseholdApp.Application.Modules.Expenses.Application.Ports;
using HouseholdApp.Application.Modules.Home.Application;
using HouseholdApp.Application.Modules.Home.Application.Ports;
using HouseholdApp.Application.Modules.Tasks.Application.Ports;
using HouseholdApp.Application.Shared.Domain;

namespace HouseholdApp.UnitTests.Modules.Home;

public sealed class HomeAgendaTests
{
    private static readonly Guid Ana = Guid.NewGuid();
    private static readonly Guid Bia = Guid.NewGuid();
    private static readonly DateOnly Today = new(2026, 12, 1);

    private static TaskSummary Task(string title, Guid? assignee, DateOnly? due) =>
        new(Guid.NewGuid(), title, null, assignee,
            due is { } d ? new DateTimeOffset(d, TimeOnly.MinValue, TimeSpan.Zero) : null, "Pending", DateTimeOffset.UtcNow);

    private static UpcomingItem Upcoming(string description, DateOnly first, long total, int occurrences = 1, int? number = null, int? count = null) =>
        new(number is null ? UpcomingSource.Recurring : UpcomingSource.Installment, Guid.NewGuid(), description, Guid.NewGuid(),
            first, occurrences, number, count, number is null ? RecurrenceFrequency.Weekly : null, Ana, total, total / 2);

    [Test]
    public async Task Counts_the_viewers_open_tasks_and_overdue_ones_that_are_theirs_or_nobodys()
    {
        IReadOnlyList<TaskSummary> open =
        [
            Task("Mine, late", Ana, Today.AddDays(-1)),
            Task("Mine, later", Ana, Today.AddDays(3)),
            Task("Nobody's, late", null, Today.AddDays(-2)),
            Task("Bia's, late", Bia, Today.AddDays(-5)),
        ];

        await Assert.That(HomeAgenda.Tasks(open, Ana, Today)).IsEqualTo(new HomeTasks(2, 2));
    }

    [Test]
    public async Task The_week_ahead_mixes_tasks_and_expenses_by_date_and_skips_others_tasks()
    {
        IReadOnlyList<TaskSummary> open =
        [
            Task("Clean bathroom", Ana, Today.AddDays(2)),
            Task("Bia's errand", Bia, Today.AddDays(1)),
            Task("Late", Ana, Today.AddDays(-1)),
            Task("Next month", null, Today.AddDays(7)),
            Task("No date", null, null),
        ];
        IReadOnlyList<UpcomingItem> upcoming =
        [
            Upcoming("Netflix", Today, 5590),
            Upcoming("Sofá", Today.AddDays(2), 30000, number: 3, count: 10),
            Upcoming("Gym", Today.AddDays(20), 9000),
            Upcoming("Feira", Today.AddDays(4), 20000, occurrences: 2),
        ];

        var agenda = HomeAgenda.Build(open, upcoming, Ana, Today);

        await Assert.That(agenda.Select(a => a.Title)).IsEquivalentTo(
            ["Netflix", "Clean bathroom", "Sofá", "Feira"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(agenda[1].IsMine).IsTrue();
        await Assert.That(agenda[2]).IsEqualTo(new AgendaItem(Today.AddDays(2), AgendaKind.Installment, "Sofá", Cents: 30000, Number: 3, Count: 10));
        await Assert.That(agenda[3].Cents).IsEqualTo(10000); // one occurrence of the two folded together
    }
}
