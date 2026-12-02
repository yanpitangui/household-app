using HouseholdApp.Application.Modules.Home.Application;
using HouseholdApp.Application.Modules.Home.Application.Ports;
using HouseholdApp.Application.Modules.Tasks.Application.Ports;

namespace HouseholdApp.UnitTests.Modules.Home;

public sealed class HomeTaskCountsTests
{
    private static readonly Guid Ana = Guid.NewGuid();
    private static readonly Guid Bia = Guid.NewGuid();
    private static readonly DateOnly Today = new(2026, 12, 1);

    private static TaskSummary Task(string title, Guid? assignee, DateOnly? due) =>
        new(Guid.NewGuid(), title, null, assignee,
            due is { } d ? new DateTimeOffset(d, TimeOnly.MinValue, TimeSpan.Zero) : null, "Pending", DateTimeOffset.UtcNow);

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

        await Assert.That(HomeTaskCounts.Count(open, Ana, Today)).IsEqualTo(new HomeTasks(2, 2));
    }
}
